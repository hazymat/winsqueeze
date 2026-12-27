using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using WinSqueeze.Server;
using WinSqueeze.Settings;
namespace WinSqueeze.Offline;

// Why the server can't be reached, in three steps: is this PC on a network, does the server's PC answer a ping, does Lyrion answer on its port (SPEC.md › Offline downloads)
public record ConnectionReport(bool Network, string NetworkKind, bool Ping, long PingMs, bool Lyrion, string LyrionProblem, int HttpStatus)
{
    public string Summary => $"network {(Network ? "up " + NetworkKind : "down")}, ping {(Ping ? PingMs + " ms" : "no reply")}, lyrion {(Lyrion ? "answers" : LyrionProblem + (HttpStatus > 0 ? " " + HttpStatus : ""))}";
}

public static class ConnectionCheck
{
    public const int PingTimeoutMs = 2000, PortTimeoutMs = 4000, ReplyTimeoutSeconds = 30; // a slow reply (VPN, busy server) is still online: status checks and Why? wait this long
    static readonly object logLock = new();

    public static async Task<ConnectionReport> RunAsync(ServerProfile profile)
    {
        var (networkUp, networkKind) = ActiveNetwork();
        var pingTask = PingAsync(profile.Host); var lyrionTask = LyrionAsync(profile);
        var (pingReplied, pingMs) = await pingTask; var (lyrionProblem, httpStatus) = await lyrionTask;
        return new ConnectionReport(networkUp, networkKind, pingReplied, pingMs, lyrionProblem == "", lyrionProblem, httpStatus);
    }

    // The connected adapter that leads somewhere (has a gateway); a VPN's own adapter counts, since it is then the route
    static (bool up, string kind) ActiveNetwork()
    {
        try
        {
            if (!NetworkInterface.GetIsNetworkAvailable()) return (false, "");
            var connected = NetworkInterface.GetAllNetworkInterfaces().Where(adapter => adapter.OperationalStatus == OperationalStatus.Up && adapter.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)).ToList();
            var routed = connected.FirstOrDefault(adapter => adapter.GetIPProperties().GatewayAddresses.Any(gateway => !gateway.Address.Equals(System.Net.IPAddress.Any))) ?? connected.FirstOrDefault();
            if (routed == null) return (false, "");
            return (true, routed.NetworkInterfaceType switch { NetworkInterfaceType.Wireless80211 => "Wi-Fi", NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx => "Ethernet", _ => routed.Name });
        }
        catch { return (true, ""); }
    }

    static async Task<(bool replied, long milliseconds)> PingAsync(string host)
    {
        try { using var ping = new Ping(); var reply = await ping.SendPingAsync(host, PingTimeoutMs); return (reply.Status == IPStatus.Success, reply.RoundtripTime); }
        catch { return (false, 0); }
    }

    // "" when Lyrion answers; else notfound (name doesn't resolve), refused (nothing listening), timeout, password, http (see status) or error
    static async Task<(string problem, int httpStatus)> LyrionAsync(ServerProfile profile)
    {
        if (await PortProblemAsync(profile) is { Length: > 0 } portProblem) return (portProblem, 0);
        try { using var lyrionClient = new LyrionClient(profile, ReplyTimeoutSeconds); await lyrionClient.GetServerStatusAsync(); return ("", 0); }
        catch (TaskCanceledException) { return ("noreply", 0); }
        catch (HttpRequestException httpError) when (httpError.StatusCode is { } statusCode) { return ((int)statusCode == 401 ? "password" : "http", (int)statusCode); }
        catch { return ("error", 0); }
    }

    // "" when Lyrion's port accepts a connection (reachable, however slow its replies); else notfound, refused, timeout, unreachable or error
    public static async Task<string> PortProblemAsync(ServerProfile profile)
    {
        try
        {
            using var portProbe = new TcpClient();
            using var portTimeout = new CancellationTokenSource(PortTimeoutMs);
            await portProbe.ConnectAsync(profile.Host, profile.Port, portTimeout.Token);
            return "";
        }
        catch (OperationCanceledException) { return "timeout"; }
        catch (SocketException socketError) { return socketError.SocketErrorCode switch { SocketError.ConnectionRefused => "refused", SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => "notfound", SocketError.TimedOut => "timeout", _ => "unreachable" }; }
        catch { return "error"; }
    }

    // The whole chain of a failed request for the log: the outer message alone ("An error occurred while sending the request") never says wrong port, https or reset
    public static string ErrorDetail(Exception requestError)
    {
        var errorParts = new List<string>();
        for (var currentError = requestError; currentError != null && errorParts.Count < 5; currentError = currentError.InnerException)
        {
            var errorKind = currentError switch { HttpRequestException { StatusCode: { } httpStatus } => $" (HTTP {(int)httpStatus})", HttpRequestException httpError when httpError.HttpRequestError != HttpRequestError.Unknown => $" ({httpError.HttpRequestError})", SocketException socketError => $" ({socketError.SocketErrorCode})", _ => "" };
            errorParts.Add(currentError.GetType().Name + errorKind + ": " + currentError.Message);
        }
        return string.Join(" <- ", errorParts);
    }

    // logs\connection.log: when and why the app went offline and came back; no addresses. Kept to its last 300 lines
    public static void Log(string line)
    {
        try
        {
            lock (logLock)
            {
                var logPath = Path.Combine(AppPaths.LogsFolder, "connection.log");
                var keptLines = File.Exists(logPath) ? File.ReadAllLines(logPath).TakeLast(299).ToList() : new List<string>();
                keptLines.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}");
                File.WriteAllLines(logPath, keptLines);
            }
        }
        catch { }
    }
}
