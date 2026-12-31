
using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json;

namespace FortnitePorting.Models.Map;

public partial class MapInfo() : ObservableObject
{
    public readonly record struct MinimapProjection(float Scale, float XOffset, float YOffset);

    // Calibrated overrides for maps whose published API minimap metadata is copy-pasted from an older island (e.g. Hera_V2).
    // Matched by substring against MapInfo.Name so all callers share one Single Source of Truth.
    private static readonly (string NameToken, MinimapProjection Projection)[] CalibratedMinimapOverrides =
    [
        // Delilah_Terrain: calibrated via Green(3D) vs Red(Minimap) minimum-red optimization.
        ("Delilah", new MinimapProjection(0.013605f, -101.0f, -10.5f)),
        // Vega_Terrain: calibrated via --test-scope=farm-align against real ALandscapeProxy weights (recall 37.6%->85.7%, bleed 22.8%->3.6%, coast 78.7%->83.4%).
        ("Vega", new MinimapProjection(0.013580f, -122.0f, -2.0f)),
    ];

    public MinimapProjection ResolveMinimapProjection()
    {
        if (!string.IsNullOrEmpty(Name))
        {
            foreach (var (token, proj) in CalibratedMinimapOverrides)
            {
                if (Name.Contains(token, StringComparison.OrdinalIgnoreCase))
                    return proj;
            }
        }
        return new MinimapProjection(Scale, XOffset, YOffset);
    }

    public static MinimapProjection ResolveMinimapProjection(MapInfo? mapInfo)
        => mapInfo?.ResolveMinimapProjection() ?? new MinimapProjection(0.015f, 0.0f, 0.0f);

    [ObservableProperty] private string? _id;
    [ObservableProperty] private string _name;
    [ObservableProperty] private int _priority = 1;
    [ObservableProperty] private string _mapPath;
    [ObservableProperty] private string? _minimapPath;
    [ObservableProperty] private string? _maskPath;
    [ObservableProperty] private float _scale;
    [ObservableProperty] private int _xOffset;
    [ObservableProperty] private int _yOffset;
    [ObservableProperty] private int _minGridDistance;
    [ObservableProperty] private bool _useMask;
    [ObservableProperty] private bool _rotateGrid = true;
    [ObservableProperty] private bool _isNonDisplay = false;

    [JsonIgnore] public bool IsPublished = false;
    [JsonIgnore] public bool IsSnapshot = false;
    [JsonIgnore] public string? SnapshotPath;

    public MapInfo(
        string name,
        string mapPath,
        string? minimapPath = null,
        string? maskPath = null,
        float scale = 1,
        int xOffset = 0,
        int yOffset = 0,
        int minGridDistance = 12800,
        bool useMask = false,
        bool rotateGrid = true,
        bool isNonDisplay = false) : this()
    {
        Name = name;
        MapPath = mapPath;
        MinimapPath = minimapPath;
        MaskPath = maskPath;
        Scale = scale;
        XOffset = xOffset;
        YOffset = yOffset;
        MinGridDistance = minGridDistance;
        UseMask = useMask;
        RotateGrid = rotateGrid;
        IsNonDisplay = isNonDisplay;
    }

    public static MapInfo CreateNonDisplay(string id, string mapPath)
    {
        return new MapInfo(
            id,
            mapPath,
            isNonDisplay: true
        );
    }

    public bool IsValid()
    {
        if (IsSnapshot)
            return !string.IsNullOrWhiteSpace(SnapshotPath) && System.IO.File.Exists(SnapshotPath);

        if (UEParse.Provider is null)
            return false;

        var isValid = true;
        
        isValid &= UEParse.Provider.Files.ContainsKey(
            UEParse.Provider.FixPath(MapPath + ".umap")
        );

        if (!IsNonDisplay)
        {
            isValid &= UEParse.Provider.Files.ContainsKey(
                UEParse.Provider.FixPath(MinimapPath + ".uasset")
            );
        }
        
        return isValid;
    }
}