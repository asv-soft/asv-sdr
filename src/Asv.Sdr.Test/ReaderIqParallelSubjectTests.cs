using System;
using System.Collections.Concurrent;
using System.Reactive.Subjects;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Asv.Sdr.Test
{
    public class ReaderIqParallelSubjectTests
    {
        private const int TestTimeoutMs = 120_000;

        [Fact(Timeout = TestTimeoutMs)]
        public async Task SubscriberCanUnsubscribeInsideOnNext()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var source = new TestReaderIqSubject<double>(2);
            using var parallel = new ReaderIqParallelSubject<double>(source);
            var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            IDisposable? subscription = null;

            subscription = parallel.Subscribe(new CallbackObserver<Memory<double>>(_ =>
            {
                subscription?.Dispose();
                received.TrySetResult();
            }));

            var publishTask = Task.Run(
                () => source.Publish(new double[] { 1, 0 }),
                cancellationToken
            );

            await publishTask.WaitAsync(cancellationToken);
            await received.Task.WaitAsync(cancellationToken);
        }

        [Fact(Timeout = TestTimeoutMs)]
        public async Task BlockingSubscriberDoesNotPreventOtherSubscribersFromReceivingSample()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var source = new TestReaderIqSubject<double>(2);
            using var parallel = new ReaderIqParallelSubject<double>(source);
            using var firstCanFinish = new ManualResetEventSlim(false);
            var firstStarted = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            var secondReceived = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );

            parallel.Subscribe(new CallbackObserver<Memory<double>>(_ =>
            {
                firstStarted.TrySetResult();
                firstCanFinish.Wait(cancellationToken);
            }));
            parallel.Subscribe(new CallbackObserver<Memory<double>>(_ =>
            {
                secondReceived.TrySetResult();
            }));

            // Publishing blocks until both subscribers finish and needs an independent thread.
            var publishTask = Task.Factory.StartNew(
                () => source.Publish(new double[] { 1, 0 }),
                cancellationToken,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default
            );

            try
            {
                await firstStarted.Task.WaitAsync(cancellationToken);
                await secondReceived.Task.WaitAsync(cancellationToken);
                Assert.False(publishTask.IsCompleted);
            }
            finally
            {
                firstCanFinish.Set();
                await publishTask.WaitAsync(cancellationToken);
            }
        }

        [Fact(Timeout = TestTimeoutMs)]
        public async Task SubscriberReusesWorkerAcrossSamples()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var source = new TestReaderIqSubject<double>(2);
            using var parallel = new ReaderIqParallelSubject<double>(source);
            var workerThreadIds = new ConcurrentQueue<int>();
            var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var receivedCount = 0;

            parallel.Subscribe(new CallbackObserver<Memory<double>>(_ =>
            {
                workerThreadIds.Enqueue(Environment.CurrentManagedThreadId);
                if (Interlocked.Increment(ref receivedCount) == 2)
                {
                    received.TrySetResult();
                }
            }));

            var publishTask = Task.Run(
                () =>
                {
                    source.Publish(new double[] { 1, 0 });
                    source.Publish(new double[] { 2, 0 });
                },
                cancellationToken
            );

            await publishTask.WaitAsync(cancellationToken);
            await received.Task.WaitAsync(cancellationToken);

            var ids = workerThreadIds.ToArray();
            Assert.Equal(2, ids.Length);
            Assert.Equal(ids[0], ids[1]);
        }

        [Fact(Timeout = TestTimeoutMs)]
        public async Task ReaderIqZipSubjectPublishesFromParallelSubjectsWhenSecondInputArrivesFirst()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var firstSource = new TestReaderIqSubject<double>(2);
            var secondSource = new TestReaderIqSubject<double>(2);
            using var firstParallel = new ReaderIqParallelSubject<double>(firstSource);
            using var secondParallel = new ReaderIqParallelSubject<double>(secondSource);
            using var secondBranch = new TestReaderIqSubject<double>(secondParallel.OutputBufferSize);
            var waitContext = new WaitTrackingContext();
            using var zipped = firstParallel.IqZip<double, double, double>(
                secondBranch,
                (input1, input2, output) =>
                {
                    output[0] = input1[0] + input2[0];
                    output[1] = input1[1] + input2[1];
                },
                2
            );
            var received = new TaskCompletionSource<double[]>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );

            zipped.Subscribe(
                new CallbackObserver<Memory<double>>(memory =>
                {
                    received.TrySetResult(memory.ToArray());
                })
            );

            using var subscription = secondParallel.Subscribe(
                new CallbackObserver<Memory<double>>(input =>
                {
                    waitContext.Run(() => secondBranch.Publish(input));
                    Assert.True(
                        received.Task.IsCompleted,
                        "The second input returned before the pair was published."
                    );
                })
            );

            // Both publishers block until the inputs are paired and need independent threads.
            var secondPublishTask = Task.Factory.StartNew(
                () => secondSource.Publish(new double[] { 10, 20 }),
                cancellationToken,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default
            );

            var completed = await Task.WhenAny(waitContext.WaitStarted, secondPublishTask)
                .WaitAsync(cancellationToken);
            await completed;
            Assert.False(secondPublishTask.IsCompleted);
            Assert.False(received.Task.IsCompleted);

            var firstPublishTask = Task.Factory.StartNew(
                () => firstSource.Publish(new double[] { 1, 2 }),
                cancellationToken,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default
            );

            var output = await received.Task.WaitAsync(cancellationToken);
            Assert.Equal(11, output[0]);
            Assert.Equal(22, output[1]);

            await Task.WhenAll(firstPublishTask, secondPublishTask).WaitAsync(cancellationToken);
        }

        [Fact(Timeout = TestTimeoutMs)]
        public async Task ReactiveParallelJoinPublishesAfterBothSourcesEmit()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            using var first = new Subject<int>();
            using var second = new Subject<int>();
            using var joined = new ReactiveParallelJoin<int, int, int>(
                first,
                second,
                (firstValue, secondValue) => firstValue + secondValue
            );
            var received = new TaskCompletionSource<int>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );

            joined.Subscribe(
                new CallbackObserver<int>(value =>
                {
                    received.TrySetResult(value);
                })
            );

            // Both publishers block at a barrier and need independent threads.
            var firstPublishTask = Task.Factory.StartNew(
                () => first.OnNext(10),
                cancellationToken,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default
            );
            var secondPublishTask = Task.Factory.StartNew(
                () => second.OnNext(32),
                cancellationToken,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default
            );

            var output = await received.Task.WaitAsync(cancellationToken);
            Assert.Equal(42, output);

            await Task.WhenAll(firstPublishTask, secondPublishTask).WaitAsync(cancellationToken);
        }

        private sealed class WaitTrackingContext : SynchronizationContext
        {
            private readonly TaskCompletionSource _waitStarted =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public WaitTrackingContext()
            {
                SetWaitNotificationRequired();
            }

            public Task WaitStarted => _waitStarted.Task;

            public void Run(Action action)
            {
                var previous = Current;
                try
                {
                    SetSynchronizationContext(this);
                    action();
                }
                finally
                {
                    SetSynchronizationContext(previous);
                }
            }

            public override int Wait(IntPtr[] waitHandles, bool waitAll, int millisecondsTimeout)
            {
                // Signal at the synchronous wait inside IqZip, before allowing the first input.
                if (waitHandles.Length == 1 && millisecondsTimeout == Timeout.Infinite)
                {
                    _waitStarted.TrySetResult();
                }

                return base.Wait(waitHandles, waitAll, millisecondsTimeout);
            }
        }

        private sealed class CallbackObserver<T> : IObserver<T>
        {
            private readonly Action<T> _onNext;

            public CallbackObserver(Action<T> onNext)
            {
                _onNext = onNext;
            }

            public void OnCompleted()
            {
            }

            public void OnError(Exception error)
            {
            }

            public void OnNext(T value)
            {
                _onNext(value);
            }
        }

        private sealed class TestReaderIqSubject<T> : IReaderIqSubject<T>
        {
            private readonly Subject<Memory<T>> _subject = new();

            public TestReaderIqSubject(int outputBufferSize)
            {
                OutputBufferSize = outputBufferSize;
            }

            public int OutputBufferSize { get; }

            public IDisposable Subscribe(IObserver<Memory<T>> observer)
            {
                return _subject.Subscribe(observer);
            }

            public void Publish(Memory<T> buffer)
            {
                _subject.OnNext(buffer);
            }

            public void Dispose()
            {
                _subject.OnCompleted();
                _subject.Dispose();
            }
        }
    }
}
