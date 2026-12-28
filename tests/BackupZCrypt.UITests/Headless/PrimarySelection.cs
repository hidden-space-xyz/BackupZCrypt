using System.Reflection;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform;

namespace BackupZCrypt.UITests.Headless;

/// <summary>
/// Gives a headless window the primary selection of X11, the clipboard text boxes fill with whatever the user
/// selects, which the headless platform does not have. What is published to it lands on the window's own
/// clipboard. It is offered only while the window routes a pointer release, the moment text boxes publish, because
/// the headless platform takes its input through the platform window this replaces.
/// </summary>
public static class PrimarySelection
{
    /// <summary>
    /// Offers a primary selection to the text boxes of a window.
    /// </summary>
    /// <param name="window">The headless window.</param>
    public static void OfferTo(Window window)
    {
        var clipboard = window.Clipboard;
        var headless = window.PlatformImpl;
        Assert.NotNull(clipboard);
        Assert.NotNull(headless);

        var clipboards = Implement<IPlatformClipboardManagerImpl>((_, _) => clipboard);
        var platform = Implement<IWindowImpl>(
            (method, arguments) =>
                method.Name == nameof(IOptionalFeatureProvider.TryGetFeature) && arguments is [Type feature] && feature == typeof(IPlatformClipboardManagerImpl)
                    ? clipboards
                    : method.Invoke(headless, arguments)
        );

        window.AddHandler(InputElement.PointerReleasedEvent, (_, _) => Use(window, platform), RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerReleasedEvent, (_, _) => Use(window, headless), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private static void Use(Window window, IWindowImpl platform)
    {
        typeof(TopLevel).GetProperty(nameof(TopLevel.PlatformImpl))!.SetValue(window, platform);
    }

    private static T Implement<T>(Func<MethodInfo, object?[]?, object?> call)
        where T : class
    {
        var proxy = DispatchProxy.Create<T, InterfaceProxy>();
        Assert.IsType<InterfaceProxy>(proxy, exactMatch: false).Call = call;
        return proxy;
    }

    /// <summary>
    /// An implementation of any interface that answers every call with one function.
    /// </summary>
    public class InterfaceProxy : DispatchProxy
    {
        internal Func<MethodInfo, object?[]?, object?>? Call { get; set; }

        /// <inheritdoc/>
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            return this.Call!(targetMethod!, args);
        }
    }
}
