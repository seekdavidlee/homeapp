using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

internal sealed class OnvifClient : IDisposable
{
    public static readonly XNamespace Device = "http://www.onvif.org/ver10/device/wsdl";
    public static readonly XNamespace Schema = "http://www.onvif.org/ver10/schema";
    private static readonly XNamespace Media = "http://www.onvif.org/ver10/media/wsdl";
    private static readonly XNamespace Events = "http://www.onvif.org/ver10/events/wsdl";
    private static readonly XNamespace Imaging = "http://www.onvif.org/ver20/imaging/wsdl";
    private static readonly XNamespace Soap = "http://www.w3.org/2003/05/soap-envelope";
    private readonly HttpClient http;
    private readonly Uri endpoint;
    private readonly NetworkCredential credential;

    public OnvifClient(Uri endpoint, string username, string password)
    {
        this.endpoint = endpoint;
        credential = new NetworkCredential(username, password);
        var credentials = new CredentialCache();
        credentials.Add(new Uri(endpoint, "/"), "Digest", credential);
        http = new HttpClient(new HttpClientHandler
        {
            Credentials = credentials,
            AllowAutoRedirect = false,
            UseProxy = false
        }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 2_000_000 };
    }

    public Task<XElement> GetDeviceInformationAsync(CancellationToken cancellation = default) =>
        SendAsync(endpoint, new XElement(Device + "GetDeviceInformation"), cancellation: cancellation);

    public async Task<XElement> GetCapabilitiesAsync(CancellationToken cancellation = default)
    {
        var response = await SendAsync(endpoint, new XElement(Device + "GetCapabilities",
            new XElement(Device + "Category", "All")), cancellation: cancellation);
        return response.Element(Device + "Capabilities")
            ?? throw new InvalidDataException("Missing ONVIF capabilities.");
    }

    private Uri Service(XElement capabilities, string service)
    {
        var address = capabilities.Element(Schema + service)?.Element(Schema + "XAddr")?.Value;
        return DeviceAddress(address, service);
    }

    private Uri DeviceAddress(string? address, string service)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            uri.Host != endpoint.Host || uri.Scheme != endpoint.Scheme || uri.UserInfo.Length != 0)
            throw new InvalidDataException($"Missing or unexpected doorbell {service} service address.");
        return uri;
    }

    public async Task<XElement[]> GetProfilesAsync(XElement capabilities, CancellationToken cancellation = default)
    {
        var response = await SendAsync(Service(capabilities, "Media"), new XElement(Media + "GetProfiles"), cancellation: cancellation);
        return response.Elements(Media + "Profiles").ToArray();
    }

    public async Task<string[]> GetEventTopicsAsync(XElement capabilities)
    {
        XNamespace topics = "http://docs.oasis-open.org/wsn/t-1";
        var response = await SendAsync(Service(capabilities, "Events"), new XElement(Events + "GetEventProperties"),
            $"{Events}/EventPortType/GetEventPropertiesRequest");
        var set = response.Element(topics + "TopicSet")
            ?? throw new InvalidDataException("Missing event topic set.");
        return set.Descendants()
            .Where(e => (string?)e.Attribute(topics + "topic") is "true" or "1" ||
                e.Element(Schema + "MessageDescription") != null)
            .Select(e => string.Join("/", e.AncestorsAndSelf().TakeWhile(a => a != set)
                .Reverse().Select(a => a.Name.LocalName)))
            .ToArray();
    }

    public async Task<Uri> GetMediaUriAsync(XElement capabilities, string token, bool snapshot, CancellationToken cancellation = default)
    {
        var operation = new XElement(Media + (snapshot ? "GetSnapshotUri" : "GetStreamUri"),
            snapshot ? null : new XElement(Media + "StreamSetup",
                new XElement(Schema + "Stream", "RTP-Unicast"),
                new XElement(Schema + "Transport", new XElement(Schema + "Protocol", "RTSP"))),
            new XElement(Media + "ProfileToken", token));
        var response = await SendAsync(Service(capabilities, "Media"), operation, cancellation: cancellation);
        var address = response.Element(Media + "MediaUri")?.Element(Schema + "Uri")?.Value;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https" or "rtsp" or "rtsps") || uri.Host.Length == 0)
            throw new InvalidDataException("Invalid media URI.");
        return uri;
    }

    public async Task<string[]> GetVideoSourcesAsync(XElement capabilities)
    {
        var response = await SendAsync(Service(capabilities, "Media"), new XElement(Media + "GetVideoSources"),
            $"{Media}GetVideoSources/");
        return response.Elements(Media + "VideoSources").Attributes("token").Select(a => a.Value).ToArray();
    }

    public async Task<XElement> GetImagingSettingsAsync(XElement capabilities, string source)
    {
        var response = await SendAsync(Service(capabilities, "Imaging"),
            new XElement(Imaging + "GetImagingSettings", new XElement(Imaging + "VideoSourceToken", source)));
        return response.Element(Imaging + "ImagingSettings")
            ?? throw new InvalidDataException("Missing imaging settings.");
    }

    public async Task<XElement[]> GetConfigurationsAsync(XElement capabilities, string kind)
    {
        var operation = new XElement(Media + $"Get{kind}Configurations");
        // Media1 uses a nonstandard action suffix for GetAudioSourceConfigurations.
        var action = kind == "AudioSource" ? $"{Media}GetAudioSourceConfigurations/" : null;
        var response = await SendAsync(Service(capabilities, "Media"), operation, action);
        return response.Elements(Media + "Configurations").ToArray();
    }

    public async Task<RtspClientSharp.ConnectionParameters> GetVideoConnectionAsync(XElement capabilities, string token,
        CancellationToken cancellation = default)
    {
        var uri = await GetMediaUriAsync(capabilities, token, snapshot: false, cancellation);
        if (uri.Scheme != "rtsp" || uri.Host != endpoint.Host)
            throw new InvalidDataException("Unexpected video service address.");
        return VideoConnection(uri, credential);
    }

    internal static RtspClientSharp.ConnectionParameters VideoConnection(Uri uri, NetworkCredential? credential)
    {
        var connection = credential == null
            ? new RtspClientSharp.ConnectionParameters(uri)
            : new RtspClientSharp.ConnectionParameters(uri, credential);
        connection.RequiredTracks = RtspClientSharp.RequiredTracks.Video;
        connection.ConnectTimeout = TimeSpan.FromSeconds(10);
        return connection;
    }

    public async IAsyncEnumerable<XElement> WatchEventsAsync(XElement capabilities,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellation)
    {
        XNamespace addressing = "http://www.w3.org/2005/08/addressing";
        XNamespace notification = "http://docs.oasis-open.org/wsn/b-2";
        var subscription = await SendAsync(Service(capabilities, "Events"),
            new XElement(Events + "CreatePullPointSubscription",
                new XElement(Events + "InitialTerminationTime", "PT5M")),
            $"{Events}/EventPortType/CreatePullPointSubscriptionRequest", cancellation);
        var reference = subscription.Element(Events + "SubscriptionReference");
        var target = DeviceAddress(reference?.Element(addressing + "Address")?.Value, "subscription");
        var parameters = reference?.Element(addressing + "ReferenceParameters")?.Elements()
            .Select(e =>
            {
                var parameter = new XElement(e);
                parameter.SetAttributeValue(addressing + "IsReferenceParameter", "true");
                return parameter;
            }).ToArray();
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                var result = await SendAsync(target, new XElement(Events + "PullMessages",
                    new XElement(Events + "Timeout", "PT8S"), new XElement(Events + "MessageLimit", 16)),
                    $"{Events}/PullPointSubscription/PullMessagesRequest", cancellation, parameters);
                yield return result;
                await Task.Delay(250, cancellation);
            }
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await SendAsync(target, new XElement(notification + "Unsubscribe"),
                "http://docs.oasis-open.org/wsn/bw-2/SubscriptionManager/UnsubscribeRequest", cleanup.Token, parameters);
        }
    }

    private async Task<XElement> SendAsync(Uri target, XElement operation, string? action = null,
        CancellationToken cancellation = default, XElement[]? parameters = null)
    {
        var name = operation.Name;
        action ??= $"{name.NamespaceName}/{name.LocalName}";
        var header = new XElement(Soap + "Header", SecurityHeader());
        if (name.LocalName is "CreatePullPointSubscription" or "PullMessages" or "Unsubscribe")
        {
            XNamespace addressing = "http://www.w3.org/2005/08/addressing";
            header.Add(new XElement(addressing + "Action", action), new XElement(addressing + "To", target.AbsoluteUri),
                new XElement(addressing + "MessageID", $"urn:uuid:{Guid.NewGuid()}"), parameters);
        }
        var envelope = new XElement(Soap + "Envelope", new XAttribute(XNamespace.Xmlns + "s", Soap),
            header, new XElement(Soap + "Body", operation));
        using var content = new StringContent(envelope.ToString(SaveOptions.DisableFormatting),
            Encoding.UTF8, "application/soap+xml");
        content.Headers.ContentType!.Parameters.Add(new("action", $"\"{action}\""));
        using var response = await http.PostAsync(target, content, cancellation);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new InvalidDataException($"{name.LocalName}: access denied. Check the verification code and device clock.");
        if (response.StatusCode != HttpStatusCode.InternalServerError)
            response.EnsureSuccessStatusCode();

        using var reader = XmlReader.Create(await response.Content.ReadAsStreamAsync(),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var body = XDocument.Load(reader).Root?.Element(Soap + "Body");
        if (body?.Element(Soap + "Fault") is { } fault)
            throw new InvalidDataException($"{name.LocalName}: {fault.Element(Soap + "Reason")?.Value ?? "SOAP fault"}");
        response.EnsureSuccessStatusCode();
        return body?.Element(name.Namespace + (name.LocalName + "Response"))
            ?? throw new InvalidDataException($"Unexpected response to {name.LocalName}.");
    }

    private XElement SecurityHeader()
    {
        const string oasis = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-";
        XNamespace security = oasis + "wssecurity-secext-1.0.xsd";
        XNamespace utility = oasis + "wssecurity-utility-1.0.xsd";
        var nonce = RandomNumberGenerator.GetBytes(20);
        var created = XmlConvert.ToString(DateTime.UtcNow, XmlDateTimeSerializationMode.Utc);
        // WS-Security UsernameToken specifies SHA-1 over raw nonce, timestamp and password.
        byte[] data = [.. nonce, .. Encoding.UTF8.GetBytes(created + credential.Password)];
        var digest = Convert.ToBase64String(SHA1.HashData(data));
        return new XElement(security + "Security",
            new XElement(security + "UsernameToken",
                new XElement(security + "Username", credential.UserName),
                new XElement(security + "Password",
                    new XAttribute("Type", oasis + "username-token-profile-1.0#PasswordDigest"), digest),
                new XElement(security + "Nonce",
                    new XAttribute("EncodingType", oasis + "soap-message-security-1.0#Base64Binary"),
                    Convert.ToBase64String(nonce)),
                new XElement(utility + "Created", created)));
    }

    public void Dispose() => http.Dispose();
}
