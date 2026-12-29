using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Pixapillars.Agents;

/// <summary>
/// Lets agents in while it is open: listens where <see cref="AgentWire"/> says
/// and has each call answered. Answers are worked out where it was opened, so
/// in the app on the main thread.
/// </summary>
public sealed class AgentDoor(string path, Func<AgentCall, CancellationToken, Task<JsonObject>> answer) : IDisposable
{
    private const int MostAtOnce = 16;
    private const UnixFileMode OnlyUser = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private static readonly TimeSpan MostToAsk = TimeSpan.FromSeconds(10);
    private readonly CancellationTokenSource _closing = new();
    private Socket? _listener;
    private int _count;

    public bool IsOpen => _listener is not null;

    /// <summary>Throws with the reason when it can't be opened.</summary>
    public void Open()
    {
        var folder = Path.GetDirectoryName(path)!;
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                throw new AgentException("Agents can't be let in on Windows yet.");
            }

            Directory.CreateDirectory(folder, OnlyUser | UnixFileMode.UserExecute);
            if (File.Exists(path))
            {
                if (IsAnswered())
                {
                    throw new AgentException("Another window of Pixapillars lets agents in already.");
                }

                // It is left from a time the app didn't end properly.
                File.Delete(path);
            }

            listener.Bind(new UnixDomainSocketEndPoint(path));
            File.SetUnixFileMode(path, OnlyUser);
            listener.Listen(MostAtOnce);
        }
        catch (Exception error)
        {
            listener.Dispose();
            throw error is SocketException or IOException or UnauthorizedAccessException ? new AgentException($"Agents can't be let in. {error.Message}") : error;
        }

        _listener = listener;
        _ = ListenAsync(listener);
    }

    public void Dispose()
    {
        if (_listener is null)
        {
            return;
        }

        _closing.Cancel();
        _listener.Dispose();
        _listener = null;
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // It is deleted the next time.
        }
    }

    private bool IsAnswered()
    {
        using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            probe.Connect(new UnixDomainSocketEndPoint(path));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private async Task ListenAsync(Socket listener)
    {
        while (!_closing.IsCancellationRequested)
        {
            Socket caller;
            try
            {
                caller = await listener.AcceptAsync(_closing.Token);
            }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                // Such as a caller that is gone again. The pause is for when something lasting is wrong.
                await Task.Delay(100);
                continue;
            }

            if (_count >= MostAtOnce)
            {
                caller.Dispose();
                continue;
            }

            _ = ServeAsync(caller);
        }
    }

    private async Task ServeAsync(Socket caller)
    {
        _count++;
        using var stream = new NetworkStream(caller, ownsSocket: true);
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        try
        {
            using var asking = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
            asking.CancelAfter(MostToAsk);
            if (await new LineReader(stream, AgentWire.LongestQuestion).NextAsync(asking.Token) is not { } line)
            {
                return;
            }

            // Nothing more is said on this connection. That it ends means that the caller doesn't wait any more.
            var ending = WatchAsync(stream, gone);
            var reply = await AnswerAsync(line, gone.Token);
            await stream.WriteAsync(AgentWire.Line(reply), gone.Token);
            caller.Shutdown(SocketShutdown.Send);
            gone.CancelAfter(MostToAsk);
            await ending;
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
            // The caller is gone, or the door closes.
        }
        finally
        {
            _count--;
        }
    }

    private async Task<JsonObject> AnswerAsync(ReadLine line, CancellationToken cancel)
    {
        try
        {
            return line.IsTooLong ? throw new AgentException("The call is too long.") : await answer(AgentWire.Read(line.Bytes), cancel);
        }
        catch (AgentException error)
        {
            return AgentWire.Say(error.Message, isError: true);
        }
    }

    private static async Task WatchAsync(Stream stream, CancellationTokenSource gone)
    {
        var one = new byte[1];
        try
        {
            await stream.ReadAsync(one, gone.Token);
            await gone.CancelAsync();
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // It is over already.
        }
    }
}

/// <summary>The other side of the door, for the helper program.</summary>
public static class AgentLine
{
    private const string Closed = "Pixapillars isn't open, or agents aren't let in. Ask the user to open it and to turn on \"Let agents work here\" in its settings.";

    public static async Task<JsonObject> CallAsync(string path, AgentCall call, CancellationToken cancel)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancel);
        }
        catch (SocketException)
        {
            throw new AgentException(Closed);
        }

        try
        {
            using var stream = new NetworkStream(socket);
            await stream.WriteAsync(AgentWire.Write(call), cancel);
            return await new LineReader(stream, AgentWire.LongestAnswer).NextAsync(cancel) is { IsTooLong: false } line && JsonNode.Parse(line.Bytes.Span) is JsonObject reply
                ? reply
                : throw new AgentException("Pixapillars was closed before it could answer. Look at the shot to see whether something was done.");
        }
        catch (Exception error) when (error is IOException or SocketException or System.Text.Json.JsonException)
        {
            throw new AgentException("The connection to Pixapillars was lost. Look at the shot to see whether something was done.");
        }
    }
}
