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
    private int _disposed;

    // Each slot holds a pooled reservation or null, and is taken and filled with
    // CompareExchange. A slot never points at another reservation, so a reservation
    // that was taken and returned while a caller looked at it cannot be handed out twice.
    private readonly PoolItemReservation?[] _slots;
    private readonly Func<T> _factory;
    private readonly Action<T> _cleanupAction;
    private readonly Action<T>? _disposeAction;

    public ItemPool(Func<T> factory, Action<T> cleanupAction, Action<T>? disposeAction = null)
    {
        _factory = factory;
        _cleanupAction = cleanupAction;
        _disposeAction = disposeAction;
        _slots = new PoolItemReservation?[Environment.ProcessorCount * 2];
    }

    public void Dispose()
    {
        if (Interlocked.CompareExchange(ref _disposed, 1, 0) == 0)
        {
            for (var i = 0; i < _slots.Length; i++)
            {
                var reservation = Interlocked.Exchange(ref _slots[i], null);

                if (reservation != null)
                {
                    _disposeAction?.Invoke(reservation.Item);
                }
            }
        }
    }

    public IPoolItemReservation<T> Get()
    {
        var slots = _slots;

        for (var i = 0; i < slots.Length; i++)
        {
            var reservation = Volatile.Read(ref slots[i]);

            if (
                reservation != null
                && Interlocked.CompareExchange(ref slots[i], null, reservation) == reservation
            )
            {
                reservation.Reserve();
                return reservation;
            }
        }

        return new PoolItemReservation(this, _factory());
    }

    private void Return(PoolItemReservation reservation)
    {
        // Don't return items to a disposed pool.
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _cleanupAction(reservation.Item);

        var slots = _slots;

        for (var i = 0; i < slots.Length; i++)
        {
            if (Interlocked.CompareExchange(ref slots[i], reservation, null) == null)
            {
                // Dispose may have emptied this slot before the item went in. Whichever of
                // the two takes it back out disposes it.
                if (
                    Volatile.Read(ref _disposed) != 0
                    && Interlocked.CompareExchange(ref slots[i], null, reservation) == reservation
                )
                {
                    _disposeAction?.Invoke(reservation.Item);
                }

                return;
            }
        }

        _disposeAction?.Invoke(reservation.Item);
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

        public void Reserve()
        {
            Volatile.Write(ref _returned, 0);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _returned, 1) == 0)
            {
                _pool.Return(this);
            }
        }
    }
}
