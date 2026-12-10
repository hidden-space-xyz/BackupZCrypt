using System.Globalization;

using Avalonia.Headless;

namespace BackupZCrypt.UITests.Headless;

/// <summary>
/// One headless Avalonia session for the whole test assembly, registered as an assembly fixture. Every
/// UI interaction must run through one of the <c>RunAsync</c> methods, which execute on the session's UI
/// thread and observe the current test's cancellation token.
/// </summary>
/// <remarks>
/// <para>
/// The session is deliberately never disposed: its UI thread is a background thread that ends with the
/// test process, while disposing the session from the fixture blocks the end of the run.
/// </para>
/// <para>
/// The UI thread and every thread the operations start on default to the invariant culture, so text the
/// views format, such as progress and result captions, never depends on the machine's language, whether it
/// is formatted inside a test's own call or in a dispatcher job that runs between two of them.
/// </para>
/// </remarks>
public sealed class HeadlessSession
{
    private readonly HeadlessUnitTestSession session;

    /// <summary>
    /// Initializes a new instance of the <see cref="HeadlessSession"/> class and starts the headless application.
    /// </summary>
    public HeadlessSession()
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

        this.session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp), AvaloniaTestIsolationLevel.PerAssembly);
    }

    /// <summary>
    /// Runs an action on the UI thread.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <returns>A task that completes when the action has run.</returns>
    public Task RunAsync(Action action)
    {
        return this.session.Dispatch(action, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Runs a function on the UI thread and returns its result.
    /// </summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="function">The function.</param>
    /// <returns>The function's result.</returns>
    public Task<T> RunAsync<T>(Func<T> function)
    {
        return this.session.Dispatch(function, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Runs an asynchronous function on the UI thread, with continuations kept on that thread, and returns
    /// its result.
    /// </summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="function">The function.</param>
    /// <returns>The function's result.</returns>
    public Task<T> RunAsync<T>(Func<Task<T>> function)
    {
        return this.session.Dispatch(function, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Runs an asynchronous function on the UI thread, with continuations kept on that thread.
    /// </summary>
    /// <param name="function">The function.</param>
    /// <returns>A task that completes when the function's task has completed.</returns>
    public Task RunAsync(Func<Task> function)
    {
        return this.session.Dispatch(
            async () =>
            {
                await function();
                return true;
            },
            TestContext.Current.CancellationToken
        );
    }
}
