using System.Collections.Concurrent;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CUE4Parse.GameTypes.FN.Assets.Exports.DataAssets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Engine;
using FortnitePorting.CUE4Parse.Extensions;

namespace FortnitePorting.Extensions;

public static class CUE4ParseExtensions
{
    // Cache resolved MarkerDisplay structs per VehicleActorClass path so Cars tab enumeration
    // loads each BR vehicle Blueprint AT MOST ONCE instead of 3x (LowRes + HighRes + DisplayName)!
    private static readonly ConcurrentDictionary<string, (FStructFallback? Primary, FStructFallback? Super)> _vehicleMarkerCache = new(StringComparer.OrdinalIgnoreCase);

    extension(UObject asset)
    {
        public T? GetVehicleMetadata<T>(Func<IPropertyHolder, T?> selector)
        {
            static FStructFallback? GetMarkerDisplay(UBlueprintGeneratedClass? blueprint)
            {
                var obj = blueprint?.ClassDefaultObject.Load();
                return obj?.GetOrDefault<FStructFallback>("MarkerDisplay");
            }

            if (selector(asset) is { } fromAsset)
                return fromAsset;

            var cacheKey = asset.GetPathName();
            var (marker, superMarker) = _vehicleMarkerCache.GetOrAdd(cacheKey, _ =>
            {
                try
                {
                    if (!asset.TryGetValue(out UBlueprintGeneratedClass vehicle, "VehicleActorClass") || vehicle is null)
                        return (null, null);
                    var primary = GetMarkerDisplay(vehicle);
                    var vehicleSuper = vehicle.SuperStruct?.Load<UBlueprintGeneratedClass>();
                    var super = GetMarkerDisplay(vehicleSuper);
                    return (primary, super);
                }
                catch
                {
                    return (null, null);
                }
            });

            if (marker is not null && selector(marker) is { } fromMarker)
                return fromMarker;

            return superMarker is not null ? selector(superMarker) : default;
        }

        public T? GetVehicleMetadata<T>(params string[] names) where T : class
            => asset.GetVehicleMetadata(holder => holder.GetAnyOrDefault<T?>(names));

        public string? GetVehicleIconPath(params string[] names)
            => asset.GetVehicleMetadata(holder => holder.GetObjectPath(names));

        public Bitmap? GetEditorIconBitmap()
        {
            var typeName = asset switch
            {
                UBuildingTextureData => "DataAsset",
                _ => asset.GetType().Name[1..]
            };

            typeName = typeName.Replace("EditorOnlyData", string.Empty);

            var filePath = $"avares://FortnitePorting/Assets/Unreal/{typeName}_64x.png";
            return !AssetLoader.Exists(new Uri(filePath)) ? null : ImageExtensions.AvaresBitmap(filePath);
        }
    }
}
