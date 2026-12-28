namespace HomeApp;

internal static class DoorbellChime
{
    internal static readonly byte[] Melody = CreateMelody();

    private static byte[] CreateMelody()
    {
        const int rate = 44100, samples = rate * 2;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)1); // mono
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples * 2);
        for (var i = 0; i < samples; i++)
        {
            var time = (double)i / rate;
            var sound = Bell(time, 659.25) + Bell(time - 0.48, 523.25);
            writer.Write((short)(15000 * sound * Math.Min(1, (2 - time) * 20)));
        }
        return stream.ToArray();
    }

    private static double Bell(double time, double frequency)
    {
        if (time <= 0) return 0;
        var phase = Math.Tau * frequency * time;
        return Math.Min(1, time * 100) * Math.Exp(-3 * time) *
            (Math.Sin(phase) + 0.2 * Math.Sin(2.01 * phase));
    }
}
