using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Intrinsics.X86;

namespace CIPHER.Brain;

/// <summary>
/// Lazily manages an optional local <c>llama-server.exe</c> subprocess backed by a lightweight
/// <c>.gguf</c> model (e.g. SmolLM2-360M or Qwen2.5-0.5B) on <c>127.0.0.1</c>, unloading it
/// automatically after 5 minutes of inactivity so idle memory returns to baseline.
/// </summary>
public sealed class LocalSlmProcessManager : IAsyncDisposable
{
    private readonly TimeSpan _idleTimeout;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _process;
    private int _port;
    private Timer? _idleTimer;

    public LocalSlmProcessManager(TimeSpan? idleTimeout = null)
    {
        _idleTimeout = idleTimeout ?? TimeSpan.FromMinutes(5);
    }

    public bool HasStagedGgufModel(out string? serverExe, out string? ggufPath, out string? unavailableReason)
    {
        serverExe = FindLlamaServerExecutable();
        ggufPath = FindGgufModelFile();

        if (serverExe is null || ggufPath is null)
        {
            unavailableReason = "No staged local GGUF model/llama-server was found (run stage-brain.bat or start Ollama locally).";
            return false;
        }

        if (X86Base.IsSupported && !Avx2.IsSupported)
        {
            unavailableReason = "This x64 CPU does not advertise AVX2; skipping native llama-server to avoid illegal-instruction faults.";
            return false;
        }

        unavailableReason = null;
        return true;
    }

    public async Task<string?> EnsureStartedAndGetBaseUrlAsync(CancellationToken cancellationToken = default)
    {
        if (!HasStagedGgufModel(out var serverExe, out var ggufPath, out _))
        {
            return null;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            TouchIdleTimer();
            if (_process is { HasExited: false } && _port > 0)
            {
                return $"http://127.0.0.1:{_port}/v1";
            }

            StopProcessLocked();
            _port = AllocateLoopbackPort();
            var threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

            var psi = new ProcessStartInfo
            {
                FileName = serverExe!,
                Arguments = $"--host 127.0.0.1 --port {_port} -m \"{ggufPath}\" -c 2048 -t {threads} --log-disable",
                WorkingDirectory = Path.GetDirectoryName(serverExe!) ?? Environment.CurrentDirectory,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            _process = Process.Start(psi);
            if (_process is null)
            {
                return null;
            }

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
            while (DateTimeOffset.UtcNow < deadline && !_process.HasExited)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    using var resp = await http.GetAsync($"http://127.0.0.1:{_port}/health", cancellationToken).ConfigureAwait(false);
                    if (resp.IsSuccessStatusCode)
                    {
                        return $"http://127.0.0.1:{_port}/v1";
                    }
                }
                catch
                {
                    // Still warming up.
                }

                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }

            StopProcessLocked();
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void TouchIdleTimer()
    {
        _idleTimer?.Dispose();
        _idleTimer = new Timer(_ =>
        {
            if (_gate.Wait(0))
            {
                try
                {
                    StopProcessLocked();
                }
                finally
                {
                    _gate.Release();
                }
            }
        }, null, _idleTimeout, Timeout.InfiniteTimeSpan);
    }

    private void StopProcessLocked()
    {
        try
        {
            if (_process is { HasExited: false })
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(2000);
            }
        }
        catch
        {
            // Best-effort subprocess cleanup.
        }
        finally
        {
            _process?.Dispose();
            _process = null;
            _port = 0;
        }
    }

    private static string? FindLlamaServerExecutable()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "tools", "llama", "llama-server.exe")
        };

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            candidates.Add(Path.Combine(localAppData, "CIPHER", "tools", "llama", "llama-server.exe"));
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? FindGgufModelFile()
    {
        var roots = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "models", "llm")
        };

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            roots.Add(Path.Combine(localAppData, "CIPHER", "models", "llm"));
        }

        foreach (var root in roots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            var gguf = Directory.EnumerateFiles(root, "*.gguf", SearchOption.TopDirectoryOnly).FirstOrDefault();
            if (gguf is not null)
            {
                return gguf;
            }
        }

        return null;
    }

    private static int AllocateLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public ValueTask DisposeAsync()
    {
        _idleTimer?.Dispose();
        _idleTimer = null;
        StopProcessLocked();
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }
}
