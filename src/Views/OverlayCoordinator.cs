using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Clicky.Models;
using Clicky.Services;
using Clicky.ViewModels;

namespace Clicky.Views;

/// <summary>
/// Owns the on-screen overlays and keeps them in sync with the view model:
/// the red recording indicator (while recording) and the numbered positions overlay
/// (while "show positions" is toggled on).
/// </summary>
public sealed class OverlayCoordinator : IDisposable
{
    private readonly MainViewModel _vm;
    private readonly IVirtualDesktopMetrics _desktop;
    private readonly DispatcherTimer _refreshTimer;

    private RecordingIndicatorWindow? _indicator;
    private PositionsOverlayWindow? _positions;
    private int _positionsSignature;

    public OverlayCoordinator(MainViewModel vm, IVirtualDesktopMetrics desktop)
    {
        _vm = vm;
        _desktop = desktop;
        _vm.PropertyChanged += OnViewModelPropertyChanged;

        // Rows are edited in place (coordinates, deletes during recording, ...), so poll a
        // cheap signature instead of wiring every row; the timer only runs while visible.
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(250),
        };
        _refreshTimer.Tick += (_, _) => RefreshPositions(force: false);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.IsRecording):
            case nameof(MainViewModel.MovementOn):
                UpdateIndicator();
                break;
            case nameof(MainViewModel.ShowPositions):
                UpdatePositions();
                break;
        }
    }

    private void UpdateIndicator()
    {
        if (_vm.IsRecording)
        {
            _indicator ??= CreateIndicator();
            _indicator.SetMode(_vm.MovementOn);
        }
        else if (_indicator is not null)
        {
            _indicator.Close();
            _indicator = null;
        }
    }

    private RecordingIndicatorWindow CreateIndicator()
    {
        var window = new RecordingIndicatorWindow(PrimaryMonitorBounds());
        window.Show();
        return window;
    }

    private void UpdatePositions()
    {
        if (_vm.ShowPositions)
        {
            _positions ??= CreatePositions();
            RefreshPositions(force: true);
            _refreshTimer.Start();
        }
        else
        {
            _refreshTimer.Stop();
            _positions?.Close();
            _positions = null;
        }
    }

    private PositionsOverlayWindow CreatePositions()
    {
        var window = new PositionsOverlayWindow(_desktop.PhysicalBounds);
        window.Show();
        return window;
    }

    private void RefreshPositions(bool force)
    {
        if (_positions is null)
            return;
        var rows = _vm.Rows.Select(r => r.Row).ToList();
        int signature = Signature(rows);
        if (!force && signature == _positionsSignature)
            return;
        _positionsSignature = signature;
        _positions.Render(rows);
    }

    private static int Signature(IReadOnlyList<ActionRow> rows)
    {
        var hash = new HashCode();
        foreach (var row in rows)
        {
            hash.Add(row.Id);
            hash.Add(row.Enabled);
            hash.Add(row.X);
            hash.Add(row.Y);
            if (row is ClickRow click)
            {
                hash.Add(click.Button);
            }
            else if (row is MoveRow move)
            {
                hash.Add(move.Points.Count);
                hash.Add(move.StartClickButton);
                hash.Add(move.EndClickButton);
                if (move.Points.Count > 0)
                {
                    hash.Add(move.Points[0]);
                    hash.Add(move.Points[^1]);
                }
            }
        }
        return hash.ToHashCode();
    }

    private static Rect PrimaryMonitorBounds()
        => new(0, 0, GetSystemMetrics(0), GetSystemMetrics(1));

    public void Dispose()
    {
        _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _refreshTimer.Stop();
        _indicator?.Close();
        _positions?.Close();
        _indicator = null;
        _positions = null;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
