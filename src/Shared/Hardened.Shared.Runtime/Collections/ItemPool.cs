namespace Hardened.Shared.Runtime.Collections;

public interface IItemPool<T>
{
    IPoolItemReservation<T> Get();
}

public interface IPoolItemReservation<T> : IDisposable
{
    T Item { get; }
}

public class ItemPool<T> : IItemPool<T>, IDisposable
{
    private const int Empty = 0;
    private const int Busy = 1;
    private const int Full = 2;

    private int _disposed;

    // Each slot holds an item, not a link to another slot, and moves between Empty and
    // Full through Busy with CompareExchange. A slot that is Busy is skipped rather than
    // waited on. T has no class constraint, so the slot cannot use null to mean empty.
    private readonly Slot[] _slots;
    private readonly Func<T> _factory;
    private readonly Action<T> _cleanupAction;
    private readonly Action<T>? _disposeAction;

    public ItemPool(Func<T> factory, Action<T> cleanupAction, Action<T>? disposeAction = null)
    {
        _factory = factory;
        _cleanupAction = cleanupAction;
        _disposeAction = disposeAction;
        _slots = new Slot[Environment.ProcessorCount * 2];
    }

    public void Dispose()
    {
        if (Interlocked.CompareExchange(ref _disposed, 1, 0) == 0)
        {
            for (var i = 0; i < _slots.Length; i++)
            {
                if (TryTake(ref _slots[i], out var item))
                {
                    _disposeAction?.Invoke(item);
                }
            }
        }
    }

    // A new reservation per borrow, so a reservation is never handed out twice and a stale
    // Dispose cannot return an item another caller holds.
    public IPoolItemReservation<T> Get()
    {
        var slots = _slots;

        for (var i = 0; i < slots.Length; i++)
        {
            if (TryTake(ref slots[i], out var item))
            {
                return new PoolItemReservation(this, item);
            }
        }

        return new PoolItemReservation(this, _factory());
    }

    private void Return(T item)
    {
        // Don't return items to a disposed pool.
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _cleanupAction(item);

        var slots = _slots;

        for (var i = 0; i < slots.Length; i++)
        {
            ref var slot = ref slots[i];

            if (Interlocked.CompareExchange(ref slot.State, Busy, Empty) == Empty)
            {
                slot.Item = item;
                Interlocked.Exchange(ref slot.State, Full);

                // Dispose may have passed this slot before the item went in. Whichever of
                // the two takes it back out disposes it.
                if (Volatile.Read(ref _disposed) != 0 && TryTake(ref slot, out var taken))
                {
                    _disposeAction?.Invoke(taken);
                }

                return;
            }
        }

        _disposeAction?.Invoke(item);
    }

    private static bool TryTake(ref Slot slot, out T item)
    {
        if (
            Volatile.Read(ref slot.State) == Full
            && Interlocked.CompareExchange(ref slot.State, Busy, Full) == Full
        )
        {
            item = slot.Item!;
            slot.Item = default;
            Volatile.Write(ref slot.State, Empty);

            return true;
        }

        item = default!;

        return false;
    }

    private struct Slot
    {
        public int State;
        public T? Item;
    }

    private sealed class PoolItemReservation : IPoolItemReservation<T>
    {
        private readonly ItemPool<T> _pool;
        private int _returned;

        public PoolItemReservation(ItemPool<T> pool, T item)
        {
            _pool = pool;
            Item = item;
        }

        public T Item { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _returned, 1) == 0)
            {
                _pool.Return(Item);
            }
        }
    }
}
