using System.Threading.Channels;
using DeskBridge.Agent.Core.Input;

namespace DeskBridge.Agent.Windows.Input;

/// <summary>
/// Applies input on a dedicated thread so capture or a slow send never delays a click. Each drain
/// coalesces the queued backlog before injecting it.
/// </summary>
public sealed class InputWorker : IDisposable
{
    private static readonly TimeSpan JoinTimeout = TimeSpan.FromSeconds(2);

    private readonly Channel<InputCommand> _queue = Channel.CreateUnbounded<InputCommand>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly IInputInjector _injector;
    private readonly Action<Exception>? _onError;
    private readonly InputCommand? _onStop;
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _thread;

    /// <summary>
    /// Raised on the worker thread after each injected (possibly coalesced) command. Subscribers
    /// must return quickly. The capture scheduler uses this to wake capture shortly after input.
    /// </summary>
    public event Action? InputApplied;

    /// <param name="onStop">
    /// Injected on the worker thread as the very last command when the worker stops, after the queue is dropped:
    /// the agent passes <see cref="ReleaseAllKeys"/>, so stopping (sharing paused, re-enroll, exit) never leaves a
    /// key held down. <see cref="InputApplied"/> is not raised for it.
    /// </param>
    public InputWorker(IInputInjector injector, Action<Exception>? onError = null, InputCommand? onStop = null)
    {
        _injector = injector;
        _onError = onError;
        _onStop = onStop;
        _thread = new Thread(Run) { IsBackground = true, Name = "DeskBridge input" };
        _thread.Start();
    }

    /// <summary>Queues a command. Returns false after <see cref="Dispose"/>.</summary>
    public bool TryEnqueue(InputCommand command) => _queue.Writer.TryWrite(command);

    /// <summary>
    /// Stops the worker. Commands still queued are dropped and only the <c>onStop</c> command is injected, so no
    /// other input is injected after this returns (unless the caller is the worker thread itself, which cannot be
    /// joined).
    /// </summary>
    public void Dispose()
    {
        _queue.Writer.TryComplete();
        _stop.Cancel();
        if (Thread.CurrentThread != _thread)
        {
            _thread.Join(JoinTimeout);
        }
    }

    private void Run()
    {
        var pending = new List<InputCommand>();
        try
        {
            while (_queue.Reader.WaitToReadAsync(_stop.Token).AsTask().GetAwaiter().GetResult())
            {
                while (_queue.Reader.TryRead(out InputCommand? command))
                {
                    InputCoalescer.Add(pending, command);
                }

                foreach (InputCommand command in pending)
                {
                    if (_stop.IsCancellationRequested)
                    {
                        return;
                    }
                    Apply(command);
                }
                pending.Clear();
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // Dispose requested the stop.
        }
        finally
        {
            if (_onStop is not null)
            {
                try
                {
                    _injector.Inject(_onStop);
                }
                catch (Exception ex)
                {
                    _onError?.Invoke(ex);
                }
            }
        }
    }

    private void Apply(InputCommand command)
    {
        try
        {
            _injector.Inject(command);
            InputApplied?.Invoke();
        }
        catch (Exception ex)
        {
            // One failed injection must not stop the queue; the next command still goes through.
            _onError?.Invoke(ex);
        }
    }
}
