using System.IO.Pipes;
using System.Text.Json;

namespace Dinlet;

/// <summary>Windows'tan gelen istek: pencereyi öne getir, yürüt, listeye ekle ya da Windows açılırken sessizce başla.</summary>
internal enum Verb { Activate, Play, Add, StartHidden }

internal sealed record Request(Verb Verb, string[] Paths);

/// <summary>
/// Dinlet zaten açıkken yapılan istekleri açık olana iletir. Yalnızca aynı Windows kullanıcısı bağlanabilir;
/// dosya yollarından başka bir şey taşınmaz ve hiçbir şey çalıştırılmaz.
/// </summary>
internal sealed class InstanceChannel : IDisposable
{
    private const int MaxMessage = 4 * 1024 * 1024;
    private readonly CancellationTokenSource _stop = new();

    public InstanceChannel(string key, Action<Request> received) => _ = Listen(PipeName(key), received);

    private static string PipeName(string key) => "Dinlet." + key;

    private async Task Listen(string name, Action<Request> received)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(name, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
                using var message = new MemoryStream();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(3000);
                var buffer = new byte[8192];
                int n;
                while ((n = await pipe.ReadAsync(buffer, timeout.Token)) > 0 && message.Length < MaxMessage) message.Write(buffer, 0, n);
                if (JsonSerializer.Deserialize<Request>(message.ToArray()) is { Paths: not null } request) received(request);
            }
            catch (Exception e) when (e is IOException or JsonException or OperationCanceledException) { }
        }
    }

    public static bool Send(string key, Request request)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName(key), PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(5000);
            pipe.Write(JsonSerializer.SerializeToUtf8Bytes(request));
            return true;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { return false; }
    }

    public void Dispose() => _stop.Cancel();
}
