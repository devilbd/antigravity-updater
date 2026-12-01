using AntigravityUpdater.Core.Models;
using AntigravityUpdater.Core.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace AntigravityUpdater.Desktop.Views;

public sealed partial class RunningProcessDialog : Window
{
    private readonly IReadOnlyList<RunningProcessInfo> _runningProcesses;

    public RunningProcessDialog()
        : this([], AntigravityProduct.AntigravityApp)
    {
    }

    public RunningProcessDialog(
        IReadOnlyList<RunningProcessInfo> runningProcesses,
        AntigravityProduct targetProduct)
    {
        InitializeComponent();
        _runningProcesses = runningProcesses;

        var targetName = FormatProductName(targetProduct);
        bool targetIsRunning = runningProcesses.Any(p => p.Product == targetProduct);

        SummaryText.Text = targetIsRunning
            ? $"{targetName} (or another Antigravity app) is currently running. Close it before replacing the application folder?"
            : $"A sibling Antigravity application is currently running while you are updating {targetName}. You can close it first or continue updating {targetName}.";

        ContinueAnywayButton.IsVisible = !targetIsRunning;

        foreach (var group in runningProcesses.GroupBy(p => p.Product))
        {
            var samplePath = group.Select(g => g.ExecutablePath).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
            var label = $"{FormatProductName(group.Key)} — {group.Count()} process(es)";
            if (!string.IsNullOrWhiteSpace(samplePath))
                label += $"\n{samplePath}";

            ProcessListPanel.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap
            });
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close(new RunningProcessDecision(RunningProcessChoice.Cancel, []));
        }
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (e.Source is Visual visual &&
            visual.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        BeginMoveDrag(e);
    }

    private void OnCloseAndContinueClicked(object? sender, RoutedEventArgs e)
    {
        Close(new RunningProcessDecision(RunningProcessChoice.CloseAndContinue, _runningProcesses));
    }

    private void OnContinueAnywayClicked(object? sender, RoutedEventArgs e)
    {
        Close(new RunningProcessDecision(RunningProcessChoice.ContinueWithoutClosing, []));
    }

    private void OnCancelClicked(object? sender, RoutedEventArgs e)
    {
        Close(new RunningProcessDecision(RunningProcessChoice.Cancel, []));
    }

    private static string FormatProductName(AntigravityProduct product) => product switch
    {
        AntigravityProduct.AntigravityApp => "Antigravity App",
        AntigravityProduct.AntigravityIde => "Antigravity IDE",
        _ => product.ToString()
    };
}
