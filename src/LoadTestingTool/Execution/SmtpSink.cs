using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LoadTestingTool.Execution;

/// <summary>
/// A small receiving mail server for tests: the system under test sends its mails to this PC and port (plain SMTP, no login),
/// and the Mail step with <c>server=smtp://0.0.0.0:2525</c> picks them up. The mails stay in memory only.
/// </summary>
public sealed class SmtpSink : IDisposable
{
    private static readonly Dictionary<int, SmtpSink> Sinks = [];
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<FetchedMail> _mails = [];

    private SmtpSink(IPAddress address, int port)
    {
        _listener = new TcpListener(address, port);
        _listener.Start();
        _ = Task.Run(AcceptAsync);
    }

    /// <summary>The port it listens on (the real one when 0 was asked).</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>The mails received so far, newest first.</summary>
    public IReadOnlyList<FetchedMail> Mails { get { lock (_mails) return _mails.OrderByDescending(m => m.Date).ToList(); } }

    /// <summary>The address of a Mail step's server text (<c>smtp://0.0.0.0:2525</c>, <c>smtp://:2525</c>, <c>smtp://2525</c>), or null when it is not one.</summary>
    public static (IPAddress Address, int Port)? Parse(string server)
    {
        var text = (server ?? string.Empty).Trim();
        if (!text.StartsWith("smtp://", StringComparison.OrdinalIgnoreCase)) return null;
        text = text["smtp://".Length..].TrimEnd('/');
        var colon = text.LastIndexOf(':');
        var host = colon >= 0 ? text[..colon] : text.All(char.IsDigit) && text.Length > 0 ? string.Empty : text;
        var portText = colon >= 0 ? text[(colon + 1)..] : text.All(char.IsDigit) ? text : string.Empty;
        var address = host.Length == 0 || host is "0.0.0.0" or "*" ? IPAddress.Any : IPAddress.TryParse(host, out var ip) ? ip : host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? IPAddress.Loopback : IPAddress.Any;
        return (address, int.TryParse(portText, out var port) ? port : 2525);
    }

    /// <summary>The receiver on a port: started when it is not running yet, the same one for every step (it must be listening before the system sends).</summary>
    public static SmtpSink Ensure(IPAddress address, int port)
    {
        lock (Sinks)
        {
            if (port != 0 && Sinks.TryGetValue(port, out var running)) return running;
            var sink = new SmtpSink(address, port);
            Sinks[sink.Port] = sink;
            return sink;
        }
    }

    public static void StopAll() { lock (Sinks) { foreach (var sink in Sinks.Values) sink.Dispose(); Sinks.Clear(); } }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); } catch (Exception) { return; }
            _ = Task.Run(() => TalkAsync(client));
        }
    }

    private async Task TalkAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.Latin1, false, 4096, leaveOpen: true);
                async Task Say(string line) { var bytes = Encoding.ASCII.GetBytes(line + "\r\n"); await stream.WriteAsync(bytes, _stop.Token); }
                await Say("220 test-mailbox ready");
                var recipients = new List<string>();
                while (await reader.ReadLineAsync(_stop.Token) is { } line)
                {
                    var command = line.TrimEnd();
                    var upper = command.ToUpperInvariant();
                    if (upper.StartsWith("EHLO") || upper.StartsWith("HELO")) await Say("250 test-mailbox");
                    else if (upper.StartsWith("MAIL FROM")) { recipients.Clear(); await Say("250 OK"); }
                    else if (upper.StartsWith("RCPT TO"))
                    {
                        var address = command[(command.IndexOf(':') + 1)..].Trim().Trim('<', '>').Split('>')[0].Trim();
                        recipients.Add(address); await Say("250 OK");
                    }
                    else if (upper == "DATA")
                    {
                        await Say("354 End data with <CR><LF>.<CR><LF>");
                        var data = new StringBuilder();
                        while (await reader.ReadLineAsync(_stop.Token) is { } dataLine && dataLine != ".")
                            data.Append(dataLine.StartsWith("..") ? dataLine[1..] : dataLine).Append("\r\n");
                        Store(data.ToString(), recipients);
                        await Say("250 OK queued");
                    }
                    else if (upper == "QUIT") { await Say("221 bye"); return; }
                    else if (upper == "RSET" || upper == "NOOP") await Say("250 OK");
                    else await Say("502 not supported");
                }
            }
            catch (Exception) { /* a client that goes away in the middle of a mail */ }
        }
    }

    private void Store(string raw, List<string> recipients)
    {
        try
        {
            using var stream = new MemoryStream(Encoding.Latin1.GetBytes(raw));
            var message = MimeKit.MimeMessage.Load(stream);
            var to = recipients.Count > 0 ? string.Join(", ", recipients) : message.To.ToString();
            var body = message.TextBody ?? message.HtmlBody ?? string.Empty;
            // a mail is stamped with the time it came here: the sender's own clock may differ
            lock (_mails) { _mails.Add(new FetchedMail(message.Subject ?? string.Empty, message.From.ToString(), to, DateTimeOffset.UtcNow, body)); if (_mails.Count > 200) _mails.RemoveAt(0); }
        }
        catch (Exception) { /* not a readable mail */ }
    }

    public void Dispose() { _stop.Cancel(); try { _listener.Stop(); } catch (Exception) { } _stop.Dispose(); }
}
