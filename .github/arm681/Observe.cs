using Microsoft.Playwright;
using System.Net.Sockets;

namespace Wayfarer.Services;

/// <summary>Disposable VM only. Pause an already rendered page for independent host inspection.</summary>
internal static class Observe
{
    /// <summary>Report only roles and numeric process IDs through the qualification socket.</summary>
    internal static async Task PageAsync(IPage page, string operation)
    {
        var cdp = await page.Context.Browser!.NewBrowserCDPSessionAsync();
        var report = await cdp.SendAsync("SystemInfo.getProcessInfo")
            ?? throw new InvalidOperationException("No Chromium process report.");
        var roles = report.GetProperty("processInfo").EnumerateArray().Select(p =>
            (Role: p.GetProperty("type").GetString()?.ToLowerInvariant(), Id: p.GetProperty("id").GetInt32())).ToArray();
        await cdp.DetachAsync();
        var browser = roles.Single(p => p.Role == "browser").Id;
        var renderers = string.Join(" ", roles.Where(p => p.Role == "renderer").Select(p => p.Id));
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint("/wayfarer-681/inspect"));
        using var channel = new NetworkStream(socket);
        using var writer = new StreamWriter(channel) { AutoFlush = true };
        await writer.WriteLineAsync($"{operation} {Environment.ProcessId} {browser} {renderers}");
        using var reader = new StreamReader(channel);
        if (await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)) != "ok")
            throw new InvalidOperationException("Renderer was not verified.");
    }
}
