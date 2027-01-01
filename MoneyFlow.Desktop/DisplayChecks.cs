using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    // Layout in device-independent pixels. Allow for a taskbar and window frame.
    // This exercises the live WPF visual tree without changing the user's display.
    static readonly (int PixelsWide, int PixelsHigh, int Percent)[] DisplayCases =
    [
        (1920, 1080, 125), (1920, 1080, 150), (1366, 768, 125), (1366, 768, 150)
    ];

    int layoutsChecked;

    void CheckDisplayLayouts(string folder)
    {
        if (!smoke || !demo) throw new InvalidOperationException("Display checks require a sample workspace.");
        var original = main.RenderSize;
        var previousWidth = main.Width;
        var previousHeight = main.Height;
        var language = Sinhala ? "si" : "en";
        var page = Pages.Single(p => p.Key == vm.Page);
        var links = CheckControls<Button>(nav).ToArray();
        var selectors = CheckControls<ComboBox>(headerHost).ToArray();
        var actions = CheckControls<Button>(headerHost).ToArray();
        if (links.Length != Pages.Length || selectors.Length != 2 || actions.Length < 2)
            throw new InvalidOperationException($"Expected all navigation and header controls on {page.Key}.");

        // Validate localized names exposed to assistive technology and keyboard navigation.
        for (int i = 0; i < links.Length; i++)
            RequireTabTarget(links[i], Tr(Pages[i].Name, Pages[i].Si));
        RequireTabTarget(selectors[0], Local("Profile"));
        RequireTabTarget(selectors[1], Local("Currency"));
        foreach (var button in actions)
            RequireTabTarget(button, button.Content as string ?? button.ToolTip as string ?? "");
        if (vm.Page is "Dashboard" or "Reports" or "Transactions" or "Transfers")
        {
            var filters = CheckControls<ComboBox>(Body).Take(2).ToArray();
            if (filters.Length != 2) throw new InvalidOperationException("Missing reporting period or account selector.");
            RequireTabTarget(filters[0], Tr("Period", "කාල සීමාව"));
            RequireTabTarget(filters[1], Local("Account"));
        }

        try
        {
            foreach (var (pixelsWide, pixelsHigh, percent) in DisplayCases)
            {
                double scale = percent / 100d;
                var size = new Size(Math.Floor(pixelsWide / scale) - 16, Math.Floor(pixelsHigh / scale) - 80);
                ApplyWorkspaceSpacing(size.Width);
                // Let SizeChanged handlers recompute chart geometry and rounded card
                // clips before taking the image, even when the host window is smaller.
                main.Width = size.Width;
                main.Height = size.Height;
                main.UpdateLayout();
                main.Measure(size);
                main.Arrange(new Rect(size));
                var tag = $"{language}-{page.Key}-{pixelsWide}x{pixelsHigh}-{percent}";
                void CheckBounds(FrameworkElement element, FrameworkElement container, bool scrolls = false)
                {
                    var bounds = element.TransformToAncestor(container).TransformBounds(new Rect(element.RenderSize));
                    // A layout-rounded border can differ by a device pixel at fractional scaling.
                    if (bounds.Width <= 0 || bounds.Height <= 0 || bounds.Left < -2 || bounds.Right > container.ActualWidth + 2 ||
                        (!scrolls && (bounds.Top < -2 || bounds.Bottom > container.ActualHeight + 2)))
                        throw new InvalidOperationException($"{tag}: clipped {element.GetType().Name} {AutomationProperties.GetName(element)} at {bounds} in {container.RenderSize}.");
                }

                CheckBounds(headerHost, main);
                CheckBounds(navHost, main);
                CheckBounds(content, main);
                if (content.ActualHeight < 180 || Body.ActualWidth < 400 || Body.Children.Count == 0)
                    throw new InvalidOperationException($"{tag}: insufficient space for page content.");
                var title = CheckControls<TextBlock>(headerHost).Single(t => t.Text == Tr(page.Name, page.Si));
                CheckBounds(title, headerHost);
                foreach (var item in actions.Cast<Control>().Concat(selectors)) CheckBounds(item, headerHost);
                foreach (var link in links) CheckBounds(link, nav, scrolls: true);
                if (nav.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled ||
                    content.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled)
                    throw new InvalidOperationException($"{tag}: vertical navigation is unavailable.");
                if (page.Key is "Dashboard" or "Transactions" or "Reports" or "Settings")
                    foreach (var item in CheckControls<Control>(Body).Where(item =>
                        item.IsVisible && item is ComboBox or TextBox or Button))
                        CheckBounds(item, Body, scrolls: true);

                if (page.Key == "Dashboard")
                {
                    foreach (var panel in CheckControls<Grid>(Body).Where(grid => grid.Clip is RectangleGeometry))
                    {
                        var clip = panel.Clip.Bounds;
                        if (Math.Abs(clip.Width - panel.ActualWidth) > 2 || Math.Abs(clip.Height - panel.ActualHeight) > 2)
                            throw new InvalidOperationException($"{tag}: dashboard card clip did not follow its layout.");
                    }
                    var bitmap = new RenderTargetBitmap((int)(size.Width * scale), (int)(size.Height * scale),
                        96 * scale, 96 * scale, PixelFormats.Pbgra32);
                    bitmap.Render(main);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var output = File.Create(Path.Combine(folder, $"Display-{tag}.png"));
                    encoder.Save(output);
                }
                layoutsChecked++;
            }
        }
        finally
        {
            main.Width = previousWidth;
            main.Height = previousHeight;
            ApplyWorkspaceSpacing(ActualWidth);
            main.Measure(original);
            main.Arrange(new Rect(original));
            main.UpdateLayout();
        }
    }

    static void RequireTabTarget(Control item, string label)
    {
        var name = AutomationProperties.GetName(item);
        if (string.IsNullOrWhiteSpace(name) && item is Button { Content: string text }) name = text;
        if (!item.IsEnabled || !item.Focusable || !item.IsTabStop || string.IsNullOrWhiteSpace(label) || name != label)
            throw new InvalidOperationException($"Missing keyboard access or localized control name for {label}.");
    }
}
