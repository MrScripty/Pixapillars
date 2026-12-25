using System.Runtime.CompilerServices;

namespace Pixapillars.Pumas;

/// <summary>Reads the data of server-sent events, refusing any event larger than allowed.</summary>
public static class ServerEvents
{
    private const byte NewLine = (byte)'\n';

    public static async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAsync(
        Stream stream,
        int maxEventBytes,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var chunk = new byte[16 * 1024];
        var line = new MemoryStream();
        var data = new MemoryStream();
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            for (var start = 0; start < read;)
            {
                var end = Array.IndexOf(chunk, NewLine, start, read - start);
                line.Write(chunk, start, (end < 0 ? read : end) - start);
                if (line.Length + data.Length > maxEventBytes)
                {
                    throw new PumasException("Pumas sent more data than Pixapillars accepts.");
                }

                if (end < 0)
                {
                    break;
                }

                start = end + 1;
                if (Take(line, data))
                {
                    yield return data.ToArray();
                    data.SetLength(0);
                }
            }
        }
    }

    /// <summary>Adds a complete line to the event. A blank line ends the event; returns whether it held data.</summary>
    private static bool Take(MemoryStream line, MemoryStream data)
    {
        var text = line.GetBuffer().AsSpan(0, (int)line.Length).TrimEnd((byte)'\r');
        if (text.Length == 0)
        {
            line.SetLength(0);
            return data.Length > 0;
        }

        if (text.StartsWith("data:"u8))
        {
            if (data.Length > 0)
            {
                data.WriteByte(NewLine);
            }

            data.Write(text["data:".Length..].TrimStart((byte)' '));
        }

        line.SetLength(0);
        return false;
    }
}
