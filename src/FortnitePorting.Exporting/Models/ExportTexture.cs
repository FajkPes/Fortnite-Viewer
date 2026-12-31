using CUE4Parse.UE4.Assets.Exports.Texture;
using Newtonsoft.Json;

namespace FortnitePorting.Exporting.Models;

public record ExportTexture(
    string Path,
    bool sRGB,
    TextureCompressionSettings CompressionSettings,
    [property: JsonIgnore] UTexture2D? SourceTexture = null);