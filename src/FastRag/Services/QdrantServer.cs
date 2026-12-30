using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Qdrant.Client;

namespace FastRag.Services;

/// <summary>
/// Downloads the Qdrant vector database and runs it for as long as FastRAG is open. Only this app can reach it.
/// </summary>
public sealed class QdrantServer(IOptions<FastRagOptions> options, ILogger<QdrantServer> logger) : IDisposable
{
    public const string DownloadSize = "about 33 MB";
    private const string Version = "1.20.4";
    private const string DownloadUrl = $"https://github.com/qdrant/qdrant/releases/download/v{Version}/qdrant-x86_64-pc-windows-msvc.zip";
    // Published with the release. A download that doesn't match is refused.
    private const string DownloadHash = "ED34C8209086A91829E1315BB8771611ADA1EA6AC92D5A3D81630DAD3E33D0A0";

    private readonly string _data = Path.Combine(options.Value.ResolveDataFolder(), "vectors");
    private readonly SemaphoreSlim _starting = new(1, 1);
    private Process? _process;
    private QdrantClient? _client;

    private static string InstalledPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FastRAG", "qdrant", Version, "qdrant.exe");

    private string ProgramPath => options.Value.QdrantPath.Length > 0 ? Path.GetFullPath(options.Value.QdrantPath) : InstalledPath;

    private string ProcessFile => Path.Combine(_data, "process.txt");

    public bool IsInstalled => File.Exists(ProgramPath);

    public async IAsyncEnumerable<double> DownloadAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancel = default)
    {
        if (IsInstalled) yield break;
        if (!OperatingSystem.IsWindows())
            throw new UserException("FastRAG downloads its search database only on Windows. Set QdrantPath in appsettings.json to use your own copy of Qdrant.");

        using var http = new HttpClient();
        using var response = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? 33_000_000;

        using var zip = new MemoryStream();
        await using (var source = await response.Content.ReadAsStreamAsync(cancel))
        {
            var buffer = new byte[256 * 1024];
            for (int read; (read = await source.ReadAsync(buffer, cancel)) > 0;)
            {
                zip.Write(buffer, 0, read);
                yield return Math.Min(100, 100.0 * zip.Length / total);
            }
        }

        zip.Position = 0;
        if (Convert.ToHexString(await SHA256.HashDataAsync(zip, cancel)) != DownloadHash)
            throw new UserException("The search database download was damaged or changed, so it wasn't used. Try again later.");

        using var archive = new ZipArchive(zip);
        var program = archive.Entries.Single(entry => entry.Name == "qdrant.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(InstalledPath)!);
        // Extracted under another name first, so a half-written program is never started.
        var partial = InstalledPath + ".partial";
        program.ExtractToFile(partial, overwrite: true);
        File.Move(partial, InstalledPath, overwrite: true);
    }

    /// <summary>Starts Qdrant if it isn't running and returns a client for it.</summary>
    public async Task<QdrantClient> GetClientAsync(CancellationToken cancel = default)
    {
        if (_client is { } ready && _process is { HasExited: false }) return ready;

        await _starting.WaitAsync(cancel);
        try
        {
            if (_client is { } started && _process is { HasExited: false }) return started;
            Stop();
            await StartAsync(cancel);
            return _client!;
        }
        finally
        {
            _starting.Release();
        }
    }

    private async Task StartAsync(CancellationToken cancel)
    {
        if (!IsInstalled) throw new UserException("The search database isn't installed. Restart FastRAG to download it.");

        Directory.CreateDirectory(_data);
        StopLeftover();

        var (http, grpc) = FreePorts();
        // Other programs and web pages on this computer can't use the database without this key.
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var start = new ProcessStartInfo(ProgramPath)
        {
            WorkingDirectory = _data,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Environment =
            {
                ["QDRANT__SERVICE__HOST"] = "127.0.0.1",
                ["QDRANT__SERVICE__HTTP_PORT"] = http.ToString(),
                ["QDRANT__SERVICE__GRPC_PORT"] = grpc.ToString(),
                ["QDRANT__SERVICE__API_KEY"] = key,
                ["QDRANT__STORAGE__STORAGE_PATH"] = Path.Combine(_data, "storage"),
                ["QDRANT__STORAGE__SNAPSHOTS_PATH"] = Path.Combine(_data, "snapshots"),
                ["QDRANT__TELEMETRY_DISABLED"] = "true",
                ["QDRANT__LOG_LEVEL"] = "WARN",
            },
        };

        var lastLines = new Queue<string>();
        var process = Process.Start(start)!;
        _process = process;
        process.OutputDataReceived += Remember;
        process.ErrorDataReceived += Remember;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await File.WriteAllTextAsync(ProcessFile, process.Id.ToString(), cancel);

        using var check = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var watch = Stopwatch.StartNew();
        while (true)
        {
            if (process.HasExited || watch.Elapsed > TimeSpan.FromSeconds(60))
            {
                lock (lastLines) logger.LogError("Qdrant did not start. Its last output: {Output}", string.Join('\n', lastLines));
                Stop();
                throw new UserException("The search database didn't start. The black FastRAG window shows the reason.");
            }
            try
            {
                using var response = await check.GetAsync($"http://127.0.0.1:{http}/readyz", cancel);
                if (response.IsSuccessStatusCode) break;
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException && !cancel.IsCancellationRequested)
            {
                // It isn't listening yet.
            }
            await Task.Delay(100, cancel);
        }

        _client = new QdrantClient("127.0.0.1", grpc, https: false, apiKey: key);
        logger.LogInformation("Qdrant started in {Time:0.0} s", watch.Elapsed.TotalSeconds);

        void Remember(object sender, DataReceivedEventArgs line)
        {
            if (line.Data is null) return;
            lock (lastLines)
            {
                lastLines.Enqueue(line.Data);
                if (lastLines.Count > 20) lastLines.Dequeue();
            }
        }
    }

    /// <summary>When FastRAG is ended by force, Qdrant keeps running and blocks its files. This ends that copy only.</summary>
    private void StopLeftover()
    {
        if (!File.Exists(ProcessFile) || !int.TryParse(File.ReadAllText(ProcessFile), out var id)) return;
        try
        {
            using var process = Process.GetProcessById(id);
            // The number may since have gone to another program, so check which one it is.
            if (!string.Equals(process.MainModule?.FileName, ProgramPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return;
            process.Kill();
            process.WaitForExit(5000);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It has already ended.
        }
    }

    private static (int Http, int Grpc) FreePorts()
    {
        // Both stay open until both are chosen, so they can't be the same.
        using var first = new TcpListener(IPAddress.Loopback, 0);
        using var second = new TcpListener(IPAddress.Loopback, 0);
        first.Start();
        second.Start();
        return (((IPEndPoint)first.LocalEndpoint).Port, ((IPEndPoint)second.LocalEndpoint).Port);
    }

    private void Stop()
    {
        _client?.Dispose();
        _client = null;
        if (_process is null) return;
        try
        {
            // Qdrant writes every change to its log first, so ending it like this loses nothing.
            _process.Kill();
            _process.WaitForExit(5000);
        }
        catch (InvalidOperationException)
        {
            // It has already ended.
        }
        _process.Dispose();
        _process = null;
    }

    public void Dispose() => Stop();
}
