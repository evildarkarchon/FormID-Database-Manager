using System;
using System.Collections.Concurrent;
using System.Threading;
using FormID_Database_Manager.Services;

namespace FormID_Database_Manager.TestUtilities.Mocks;

/// <summary>
///     A controllable <see cref="IThreadDispatcher" /> that queues posted work until a test runs it, letting tests
///     toggle UI-thread access and inspect or step through queued actions deterministically.
/// </summary>
public sealed class RecordingThreadDispatcher : IThreadDispatcher
{
    private readonly ConcurrentQueue<Action> _postedActions = new();
    private int _hasAccess;
    private int _postCount;

    /// <summary>
    ///     Creates a dispatcher with configurable initial UI-thread access.
    /// </summary>
    /// <param name="hasAccess">
    ///     Initial value returned by <see cref="CheckAccess" />. Defaults to <see langword="false" /> so posted work
    ///     queues until drained.
    /// </param>
    public RecordingThreadDispatcher(bool hasAccess = false)
    {
        _hasAccess = hasAccess ? 1 : 0;
    }

    /// <summary>
    ///     Gets or sets whether <see cref="CheckAccess" /> reports that the caller is on the UI thread.
    /// </summary>
    public bool HasAccess
    {
        get => Volatile.Read(ref _hasAccess) != 0;
        set => Volatile.Write(ref _hasAccess, value ? 1 : 0);
    }

    /// <summary>
    ///     Gets the number of actions currently queued and waiting to run.
    /// </summary>
    public int PendingCount => _postedActions.Count;

    /// <summary>
    ///     Gets the total number of calls made to <see cref="Post" />.
    /// </summary>
    public int PostCount => Volatile.Read(ref _postCount);

    /// <inheritdoc />
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        Interlocked.Increment(ref _postCount);
        _postedActions.Enqueue(action);
    }

    /// <inheritdoc />
    public bool CheckAccess()
    {
        return HasAccess;
    }

    /// <summary>
    ///     Dequeues and runs the next queued action, temporarily setting <see cref="HasAccess" /> for its duration.
    /// </summary>
    /// <param name="hasAccessDuringRun">
    ///     The value <see cref="CheckAccess" /> reports while the dequeued action runs. Defaults to
    ///     <see langword="true" />.
    /// </param>
    /// <returns><see langword="true" /> if a queued action was run; <see langword="false" /> if the queue was empty.</returns>
    public bool RunNext(bool hasAccessDuringRun = true)
    {
        if (!_postedActions.TryDequeue(out var action))
        {
            return false;
        }

        var previousHasAccess = HasAccess;
        HasAccess = hasAccessDuringRun;
        try
        {
            action();
        }
        finally
        {
            HasAccess = previousHasAccess;
        }

        return true;
    }

    /// <summary>
    ///     Runs queued actions in FIFO order, including any actions posted while draining, until the queue is empty.
    /// </summary>
    /// <param name="hasAccessDuringDrain">
    ///     The value <see cref="CheckAccess" /> reports while each action runs. Defaults to
    ///     <see langword="true" />.
    /// </param>
    /// <returns>The number of actions executed.</returns>
    public int Drain(bool hasAccessDuringDrain = true)
    {
        var executed = 0;
        while (RunNext(hasAccessDuringDrain))
        {
            executed++;
        }

        return executed;
    }

    /// <summary>
    ///     Runs only the actions already queued at the start of this call, leaving any newly posted actions queued.
    /// </summary>
    /// <param name="hasAccessDuringDrain">
    ///     The value <see cref="CheckAccess" /> reports while each action runs. Defaults to
    ///     <see langword="true" />.
    /// </param>
    /// <returns>The number of actions executed.</returns>
    public int DrainPostedActions(bool hasAccessDuringDrain = true)
    {
        var actionsToDrain = _postedActions.Count;
        var executed = 0;

        for (var i = 0; i < actionsToDrain && RunNext(hasAccessDuringDrain); i++)
        {
            executed++;
        }

        return executed;
    }
}
