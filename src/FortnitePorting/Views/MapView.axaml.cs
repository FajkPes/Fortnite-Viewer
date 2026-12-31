using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using DynamicData;
using FortnitePorting.Extensions;
using FortnitePorting.Framework;
using FortnitePorting.Models.Information;
using FortnitePorting.Models.Map;
using FortnitePorting.Shared.Extensions;
using FortnitePorting.ViewModels;

namespace FortnitePorting.Views;

public partial class MapView : ViewBase<MapViewModel>
{
    private Point _lastPointerPosition;
    private bool? _dragSelectTargetState;
    
    public MapView()
    {
        InitializeComponent();
        ViewModel.GridsControl = GridsControl;
    }

    private void ApplyCellSelection(WorldPartitionGrid grid, bool select)
    {
        if (ViewModel.SelectedMap is null) return;
        if (grid.IsSelected == select) return;

        grid.IsSelected = select;

        if (select)
        {
            foreach (var map in grid.Maps)
            {
                if (!ViewModel.SelectedMap.SelectedMaps.Contains(map))
                    ViewModel.SelectedMap.SelectedMaps.Add(map);
            }
        }
        else
        {
            foreach (var map in grid.Maps)
            {
                ViewModel.SelectedMap.SelectedMaps.Remove(map);
            }
        }
    }

    private void OnCellPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control control) return;
        if (control.DataContext is not WorldPartitionGrid grid) return;
        
        var currentPoint = e.GetCurrentPoint(this);
        if (!currentPoint.Properties.IsLeftButtonPressed) return;

        // Release implicit Avalonia pointer capture so dragging smoothly hits neighboring grid cells!
        e.Pointer.Capture(null);

        var targetState = !grid.IsSelected;
        _dragSelectTargetState = targetState;
        ApplyCellSelection(grid, targetState);
    }

    private void OnCellPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is not Control control) return;
        if (control.DataContext is not WorldPartitionGrid grid) return;

        var currentPoint = e.GetCurrentPoint(this);
        if (!currentPoint.Properties.IsLeftButtonPressed)
        {
            _dragSelectTargetState = null;
            return;
        }

        if (_dragSelectTargetState is { } targetState)
        {
            ApplyCellSelection(grid, targetState);
        }
    }

    private async void OnMapPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control control) return;
        if (control.DataContext is not WorldPartitionGridMap map) return;

        await map.CopyID();
    }

    private const double MinMapZoom = 0.60;
    private const double MaxMapZoom = 12.0;

    private void OnScrollWheel(object? sender, PointerWheelEventArgs e)
    {
        if (sender is not Control control) return;

        var scaleFactor = e.Delta.Y > 0 ? 1.12 : 1.0 / 1.12;
        var currentScale = ViewModel.MapMatrix.ScaleX();
        var targetScale = Math.Clamp(currentScale * scaleFactor, MinMapZoom, MaxMapZoom);
        var clampedFactor = currentScale > 1e-5 ? targetScale / currentScale : 1.0;

        var position = e.GetPosition(control) - new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
        var newMatrix = ScaleMatrixAtPoint(ViewModel.MapMatrix, clampedFactor, position.X, position.Y);
        ViewModel.MapMatrix = ClampBounds(newMatrix, control.Bounds.Width, control.Bounds.Height);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not Control control) return;

        var currentPoint = e.GetCurrentPoint(this);

        // Smooth drag-select across grid cells while holding Left Mouse Button
        if (currentPoint.Properties.IsLeftButtonPressed && _dragSelectTargetState is { } targetState)
        {
            if (GridsControl.InputHitTest(e.GetPosition(GridsControl)) is Visual hitVisual)
            {
                var cur = hitVisual;
                while (cur is not null)
                {
                    if (cur is Control { DataContext: WorldPartitionGrid hitGrid })
                    {
                        ApplyCellSelection(hitGrid, targetState);
                        break;
                    }
                    cur = cur.Parent as Visual;
                }
            }
            _lastPointerPosition = currentPoint.Position;
            return;
        }
        else if (!currentPoint.Properties.IsLeftButtonPressed)
        {
            _dragSelectTargetState = null;
        }

        if (!currentPoint.Properties.IsRightButtonPressed)
        {
            _lastPointerPosition = currentPoint.Position;
            return;
        }

        var delta = currentPoint.Position - _lastPointerPosition;
        var translatedMatrix = ViewModel.MapMatrix * Matrix.CreateTranslation(delta.X, delta.Y);

        ViewModel.MapMatrix = ClampBounds(translatedMatrix, control.Bounds.Width, control.Bounds.Height);
        _lastPointerPosition = currentPoint.Position;
    }

    private static Matrix ClampBounds(Matrix matrix, double width, double height)
    {
        var scaledWidth = width * matrix.ScaleX();
        var scaledHeight = height * matrix.ScaleY();

        var maxTranslateX = Math.Max(0, (scaledWidth - width) / 2);
        var maxTranslateY = Math.Max(0, (scaledHeight - height) / 2);

        var translationX = matrix.OffsetX();
        var translationY = matrix.OffsetY();

        var clampedTranslateX = scaledWidth > width ? Math.Clamp(translationX, -maxTranslateX, maxTranslateX) : 0;
        var clampedTranslateY = scaledHeight > height ? Math.Clamp(translationY, -maxTranslateY, maxTranslateY) : 0;

        return Matrix.CreateTranslation(clampedTranslateX - translationX, clampedTranslateY - translationY) * matrix;
    }

    private static Matrix ScaleMatrixAtPoint(Matrix matrix, double scale, double centerX, double centerY)
    {
        return Matrix.CreateTranslation(-centerX, -centerY) *
               Matrix.CreateScale(scale, scale) *
               Matrix.CreateTranslation(centerX, centerY) *
               matrix;
    }

    private void OnMapDeleteClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control control) return;
        if (control.DataContext is not WorldPartitionGridMap map) return;

        ViewModel.SelectedMap?.SelectedMaps.Remove(map);
    }

    private void OnMainLevelIncludeChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton button) return;
        if (ViewModel.SelectedMap is not { } selected || selected.MapInfo.IsSnapshot || string.IsNullOrWhiteSpace(selected.MapInfo.MapPath))
            return;

        var mapPath = selected.MapInfo.MapPath;
        if (button.IsChecked ?? false)
        {
            if (!selected.SelectedMaps.Any(m => m.Path.Equals(mapPath, StringComparison.OrdinalIgnoreCase)))
                selected.SelectedMaps.Add(new WorldPartitionGridMap(mapPath));
        }
        else
        {
            selected.SelectedMaps.RemoveAll(map => map.Path.Equals(mapPath, StringComparison.OrdinalIgnoreCase));
        }
        
        selected.IncludeMainLevel = button.IsChecked ?? false;
    }

    private void OnAddMapPressed(object? sender, EventArgs e)
    {
        var mapInfo = new MapInfo("Unnamed", string.Empty);
        var map = new WorldPartitionMap(mapInfo);
        ViewModel.Maps.Add(map);
        ViewModel.SelectedMap = map;
        ViewModel.UseMapInfoCreator = true;
        
        AppSettings.Application.LocalMapInfos.Add(mapInfo);
    }
}