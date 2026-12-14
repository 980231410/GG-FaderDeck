using System.IO;
using System.IO.Pipes;
using System.Text;
using FaderDeck.Application;

namespace FaderDeck.App;

// The ordinary tray shortcut may win the mutex before Windows runs the delayed command.
internal static class StartupRelay
{
    internal static async Task ListenAsync(string name, Action<string> receive, CancellationToken token)
    {
        try
        {
            using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1,
                PipeTransmissionMode.Message, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var buffer = new byte[520];
            while (!token.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(2));
                    var count = await pipe.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                    var id = Encoding.Unicode.GetString(buffer, 0, count);
                    if (pipe.IsMessageComplete && count % 2 == 0 && LoginCommand.ValidId(id)) receive(id);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
                finally { pipe.Disconnect(); }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine(ex.Message);
        }
    }

    internal static bool Send(string name, string id)
    {
        if (!LoginCommand.ValidId(id)) return false;
        try
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(4000);
            client.Write(Encoding.Unicode.GetBytes(id));
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
