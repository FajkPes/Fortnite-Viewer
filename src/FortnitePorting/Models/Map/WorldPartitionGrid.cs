using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CUE4Parse.UE4.Objects.Core.Math;

namespace FortnitePorting.Models.Map;


public partial class WorldPartitionGrid : ObservableObject
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ToolTipNames))] private List<WorldPartitionGridMap> _maps = [];
    public List<WorldPartitionGridMap> HlodMaps { get; } = [];
    public string ToolTipNames => string.Join("\n", Maps.Select(map => map.Name));
    
    [ObservableProperty, NotifyPropertyChangedFor(nameof(OffsetMargin))] private FVector _position;
    [ObservableProperty] private FVector _originalPosition;
    public Thickness OffsetMargin => new(Position.X * MapInfo.Scale + MapInfo.XOffset, Position.Y * MapInfo.Scale + MapInfo.YOffset, 0, 0);

    [ObservableProperty] private double _cellSize;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(GridBrush))] private bool _isSelected;

    public SolidColorBrush GridBrush
    {
        get
        {
            if (!IsSelected)
                return SolidColorBrush.Parse("#808080");

            if (Maps.Any(map => map.Status == EWorldPartitionGridMapStatus.Exporting))
                return SolidColorBrush.Parse("#FFBA00");

            if (Maps.Count > 0 && Maps.All(map => map.Status == EWorldPartitionGridMapStatus.Finished))
                return SolidColorBrush.Parse("#00FF00");

            if (Maps.Any(map => map.Status == EWorldPartitionGridMapStatus.Waiting))
                return SolidColorBrush.Parse("#FF0000");

            return SolidColorBrush.Parse("#00CFFF");
        }
    }

    public MapInfo MapInfo;

    public WorldPartitionGrid(FVector position, MapInfo mapInfo)
    {
        OriginalPosition = position;

        var rotatedPosition = mapInfo.RotateGrid ? RotateAboutOrigin(new Vector2(position.X, position.Y), Vector2.Zero) : new Vector2(position.X, position.Y);
        Position = new FVector(rotatedPosition.X, rotatedPosition.Y, 0);
        MapInfo = mapInfo;
        CellSize = mapInfo.MinGridDistance * mapInfo.Scale / 2.0;
    }

    public void NotifyGridBrushChanged() => OnPropertyChanged(nameof(GridBrush));

    public void AddMap(string path, int hlodLevel = 0, string gridName = "", FBox cellBounds = default, int loadingRangeCm = 0, bool isAlwaysLoaded = false, int hierarchicalLevel = 0)
    {
        var map = new WorldPartitionGridMap(path)
        {
            HlodLevel = hlodLevel,
            HierarchicalLevel = hierarchicalLevel,
            IsAlwaysLoaded = isAlwaysLoaded,
            GridName = gridName,
            CellBounds = cellBounds,
            LoadingRangeCm = loadingRangeCm
        };
        if (hlodLevel > 0)
        {
            HlodMaps.Add(map);
        }
        else
        {
            map.StatusChanged += (_, _) => OnPropertyChanged(nameof(GridBrush));
            Maps.Add(map);
        }
    }
    
    public Vector2 RotateAboutOrigin(Vector2 point, Vector2 origin)
    {
        return Vector2.Transform(point - origin, Matrix3x2.CreateRotation(-MathF.PI/2f)) + origin;
    } 
    
    
}