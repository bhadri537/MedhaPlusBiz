using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MedhaPlus.Tests.Recruitment;

/// <summary>
/// A minimal SMTP server, so tests go through the real mail client. Recipients that start with "nobody" are
/// refused as unknown, "policy" as blocked, "busy" with a temporary error.
/// </summary>
public sealed class FakeSmtpServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    public ConcurrentQueue<(string To, string Data)> Received { get; } = new();
    /// <summary>Accepted recipients of each received email.</summary>
    public ConcurrentQueue<List<string>> Envelopes { get; } = new();
    public int Port { get; }

    public FakeSmtpServer()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            try
            {
                while (true) _ = HandleAsync(await _listener.AcceptTcpClientAsync());
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { /* stopped */ }
        });
    }

    private async Task HandleAsync(TcpClient client)
    {
        using var _ = client;
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
        await writer.WriteLineAsync("220 test");
        var to = "";
        var accepted = new List<string>();
        while (await reader.ReadLineAsync() is { } line)
        {
            var verb = line.Split(' ', ':')[0].ToUpperInvariant();
            if (verb == "RCPT")
            {
                to = line[(line.IndexOf('<') + 1)..line.IndexOf('>')];
                if (!to.StartsWith("nobody") && !to.StartsWith("policy") && !to.StartsWith("busy")) accepted.Add(to);
                await writer.WriteLineAsync(to.StartsWith("nobody") ? "550 5.1.1 No such user" : to.StartsWith("policy") ? "550 5.7.1 Relaying denied" : to.StartsWith("busy") ? "451 4.3.0 Try later" : "250 OK");
            }
            else if (verb == "DATA")
            {
                await writer.WriteLineAsync("354 go");
                var data = new StringBuilder();
                while (await reader.ReadLineAsync() is { } d && d != ".") data.AppendLine(d);
                Received.Enqueue((to, data.ToString()));
                Envelopes.Enqueue(accepted);
                await writer.WriteLineAsync("250 OK");
            }
            else if (verb == "QUIT")
            {
                await writer.WriteLineAsync("221 bye");
                return;
            }
            else await writer.WriteLineAsync("250 OK");
        }
    }

    public void Dispose() => _listener.Stop();
}
