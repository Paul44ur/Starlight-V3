namespace Starlight.Tools;

/// <summary>
/// Holds the questions waiting for the user's Yes or No. The main window shows the first one as a card, and voice can
/// answer it. Questions are answered in the order they came; a cancelled question is a No and leaves the queue.
/// </summary>
public sealed class ApprovalBroker : IApprovalService
{
    private readonly Lock _gate = new();
    private readonly List<Waiting> _queue = [];

    /// <summary>Raised (on any thread) when the first waiting question changes, or none is left.</summary>
    public event Action<ApprovalRequest?>? Changed;

    public ApprovalRequest? Pending
    {
        get
        {
            lock (_gate)
            {
                return _queue.Count == 0 ? null : _queue[0].Request;
            }
        }
    }

    public bool IsAsking => Pending is not null;

    public Task<ApprovalAnswer> RequestAsync(ApprovalRequest request, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return Task.FromResult(ApprovalAnswer.No);
        }
        // Continuations run off the caller's thread: an approved tool must not start inside a button click.
        var w = new Waiting(request, new TaskCompletionSource<ApprovalAnswer>(TaskCreationOptions.RunContinuationsAsynchronously));
        bool first;
        lock (_gate)
        {
            _queue.Add(w);
            first = _queue.Count == 1;
        }
        w.Registration = ct.Register(() => Remove(w, ApprovalAnswer.No));
        if (first)
        {
            Changed?.Invoke(request);
        }
        return w.Done.Task;
    }

    /// <summary>Answers the first waiting question. False when nothing is waiting.</summary>
    public bool Answer(ApprovalAnswer answer)
    {
        Waiting? w;
        lock (_gate)
        {
            w = _queue.Count == 0 ? null : _queue[0];
        }
        return w is not null && Remove(w, answer);
    }

    private bool Remove(Waiting w, ApprovalAnswer answer)
    {
        bool wasFirst;
        ApprovalRequest? next;
        lock (_gate)
        {
            var i = _queue.IndexOf(w);
            if (i < 0)
            {
                return false;
            }
            wasFirst = i == 0;
            _queue.RemoveAt(i);
            next = _queue.Count == 0 ? null : _queue[0].Request;
        }
        w.Registration?.Dispose();
        w.Done.TrySetResult(answer);
        if (wasFirst)
        {
            Changed?.Invoke(next);
        }
        return true;
    }

    private sealed class Waiting(ApprovalRequest request, TaskCompletionSource<ApprovalAnswer> done)
    {
        public ApprovalRequest Request { get; } = request;
        public TaskCompletionSource<ApprovalAnswer> Done { get; } = done;
        public CancellationTokenRegistration? Registration { get; set; }
    }
}
