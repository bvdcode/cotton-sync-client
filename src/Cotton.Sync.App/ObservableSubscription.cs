// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.App
{
    internal class ObservableSubscription<T>(Action<IObserver<T>> unsubscribe, IObserver<T> observer) : IDisposable
    {
        private readonly Action<IObserver<T>> _unsubscribe = unsubscribe ?? throw new ArgumentNullException(nameof(unsubscribe));
        private IObserver<T>? _observer = observer ?? throw new ArgumentNullException(nameof(observer));

        public void Dispose()
        {
            IObserver<T>? observer = Interlocked.Exchange(ref _observer, null);
            if (observer is not null)
            {
                _unsubscribe(observer);
            }
        }
    }
}
