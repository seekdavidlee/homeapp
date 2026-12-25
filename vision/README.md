# HomeApp Vision

Vision is an optional Python container. HomeApp samples a saved RTSP
camera's H.264 stream locally with FFmpeg. Only the JPEG and a separate
Vision bearer token go to Vision, never a camera address or credentials.
Vision does not save images, monitor RTSP streams or run actions.

The Docker build downloads the checksum-pinned [YOLOX-Tiny ONNX model](https://github.com/Megvii-BaseDetection/YOLOX/releases/tag/0.1.1rc0)
trained on COCO. The [YOLOX project](https://github.com/Megvii-BaseDetection/YOLOX/blob/main/LICENSE)
is Apache-2.0; review the upstream license and [COCO terms](https://cocodataset.org/#termsofuse)
before redistribution. The model loads once per process on CPU. No model
or Python dependencies are added to the HomeApp image.

Use an Ubuntu host with Docker Engine, permission to run Docker, `curl` 7.71 or newer,
`openssl` and port 8000 available. Run commands from the **repository root**.

## Install or update with one command

```bash
bash vision/setup.sh
```

The script creates or reuses `homeapp-network`, builds the new image, then
stops and removes the existing `homeapp-vision` container if present. It
starts the replacement, checks `/health` for up to a minute and displays
the token in your terminal. Copy it into HomeApp. The token isn't printed
when output is redirected. Don't share terminal output containing the token.

On first use the script generates a random 64-character hex token and saves
it to `~/.config/homeapp-vision/token` (or under `$XDG_CONFIG_HOME`) with
owner-only permissions. Run updates as the same Ubuntu user to reuse it.
An exported `VISION_TOKEN` overrides the file for that run without saving
the override. Unset it to use automatic token management. If replacing a
container that used a manually supplied token, update HomeApp with the new
token on the first automatic run.

Use `bash vision/setup.sh homeapp` to also connect a running HomeApp
container. For a different existing network, use
`bash vision/setup.sh --network my-network`. Repeat the same options on
updates; the script recreates the container with the specified settings.

By default, the published port is available only on the Docker host. To bind
it to the host IPv4 address selected by the route to `1.1.1.1`, use:

```bash
bash vision/setup.sh --expose
```

This needs `ip` from iproute2 and a working IPv4 route; it does not contact
that address. The script prints the selected address. `--expose` can also be
combined with a HomeApp container name or `--network my-network`. On hosts
with multiple interfaces, use `--bind <host-ipv4>` instead to choose the
address explicitly. Use four decimal octets from 0 to 255 without leading
zeroes. An invalid address is rejected before Docker is called.
The options cannot be combined. Repeat the selected
option when updating, or the container returns to localhost-only binding.

Exposing the port permits network clients to reach Vision; HTTP sends the
bearer token and images unencrypted. Restrict access with a firewall and use
HTTP only on a trusted private network. Use a trusted TLS reverse proxy for
connections over untrusted networks. Do not expose port 8000 publicly.

## Manual Docker setup

If not using the script, supply a random 32-256 character printable ASCII
token without spaces (for example `openssl rand -hex 32`):

```bash
read -rs -p 'Vision token: ' VISION_TOKEN; echo
export VISION_TOKEN
```

Build the image locally. Create the shared network only if it doesn't already
exist (check with `docker network ls`):

```bash
docker build --tag homeapp-vision ./vision
docker network create homeapp-network
```

Start the container:

```bash
docker run --detach --name homeapp-vision \
  --network homeapp-network --restart unless-stopped --env VISION_TOKEN \
  --cpus 2 --memory 1g \
  --publish 127.0.0.1:8000:8000 \
  homeapp-vision
```

If HomeApp is running on another Docker network, optionally attach it
without changing its published ports. Replace `homeapp` with its container
name and repeat after recreating HomeApp:

```bash
docker network connect homeapp-network homeapp
```

## Remove Vision

For either setup method, run `docker stop homeapp-vision` followed by
`docker rm homeapp-vision`. This keeps the network and any saved token file.

## Verify connectivity

On the Docker host:

```bash
curl -fsS --retry 12 --retry-delay 1 --retry-all-errors http://127.0.0.1:8000/health
```

If using `--expose` or `--bind`, replace `127.0.0.1` with the selected host
address.

From a temporary container on the shared network:

```bash
docker run --rm --network homeapp-network curlimages/curl -fsS http://homeapp-vision:8000/health
```

Expect `status` to be `healthy`, with versions for PyAV, OpenCV, NumPy and
ONNX Runtime plus the available inference providers. Setup retries connection
resets while Vision starts. If startup or the health check fails, it prints
the container state, exit code, out-of-memory flag, restart count, Docker
error and last 50 log lines to standard error. The Vision token is redacted
from these diagnostics. Review logs for other private details before sharing.

## Configure HomeApp

1. Open **Actions** over localhost or HTTPS and select the eye icon labeled
   **Set up HomeApp Vision**. Use
   `http://homeapp-vision:8000` on the shared private Docker network or
   `http://127.0.0.1:8000` for HomeApp running directly on the Docker host.
   If Vision is bound to a private IPv4 address on a trusted LAN, use that
   address directly, for example `http://192.168.0.110:8000`. Otherwise, use
   an HTTPS origin with a trusted certificate, e.g.
   `https://vision.example.org`. Put a TLS reverse proxy in front of the
   loopback port, forward the Authorization header, disable request body
   and credential logging and restrict access to HomeApp. Don't expose
   port 8000 publicly. HTTP sends the token and images in clear text.
2. Enter the token, **Save connection**, then **Test saved connection**.
   This calls authenticated `GET /ready` without taking a picture. `/health`
   only checks runtime availability. HomeApp protects the saved token with
   its Data Protection keys. After saving, the setup icon is disabled because
   HomeApp supports one Vision connection. Use **Edit connection** to change
   the URL or token; re-enter the token when changing the URL.
3. Create a **Save to Blob**, **Play Sound** or **Show Camera on Dashboard**
   action on the **Actions** page. Under **Device integrations > RTSP camera >
   Event actions**, choose **Person detected** as the event trigger, pick any
   saved action, and select **Save event action**.
   Choose a clip duration (1-3600 seconds) for recording actions. Remove
   the last assignment to disable background sampling. Only cameras saved
   as RTSP can use Vision. No camera event service is required.
4. Set **Minimum person confidence** on the RTSP camera (10-100%, default
   60%). Select **Save confidence**. All person detection actions on that
   camera share this threshold, even if reused on other cameras.

HomeApp samples every two seconds with at most one request in flight per
camera. All assigned actions share the same result. A match acts as motion:
sound and dashboard actions fire once until a valid nonmatch rearms them.
Recording includes pre-roll from a keyframe and runs for the configured
duration from the sample time. HomeApp pauses sampling for that camera
until **all** matching recordings end. There are no extensions. If an
object is still present when sampling resumes, a new clip may start.

A decoding failure, missing configuration, timeout (five seconds for
sampling and detection), busy service or invalid response is reported in
device diagnostics and the console. That sample triggers no actions and
does not rearm alerts. Existing recordings do not rely on Vision.
Detection is probabilistic and brief events between samples may be missed.

## API and troubleshooting

`POST /detect` expects `Authorization: Bearer <token>` and raw `image/jpeg`
(maximum 2,000,000 bytes and 12 million decoded pixels). It returns up to
100 person detections with pixel boxes `[left, top, right, bottom]` and CPU model
time in milliseconds. Example:

```json
{"detections":[{"label":"person","confidence":0.84,"box":[20,15,180,390]}],"inferenceMs":58.2}
```

For 401, check the token on both sides. For connection failures check Docker
network membership, DNS and TLS trust. For sampling failures check that the
saved RTSP URL plays H.264 video and FFmpeg is on HomeApp's PATH. For 503
(busy), check concurrent samples and CPU capacity. For missed objects,
check the camera stream, lighting and
confidence threshold. Run `uv run python -m unittest` in `vision/` for API
tests without downloading the model.
