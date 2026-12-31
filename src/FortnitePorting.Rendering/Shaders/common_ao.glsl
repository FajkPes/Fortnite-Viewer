// Shared 4-level alpha-channel Ambient Occlusion (AO) tag contract.
// Encoded into _sceneColorTex.a (RGBA8) so 3-way AO filtering costs 0 extra VRAM and 0 extra passes.
const float AO_TAG_SOLID = 1.0;
const float AO_TAG_TREE_BUSH = 0.67;
const float AO_TAG_GRASS = 0.33;
const float AO_TAG_CROP = 0.0;

// Returns true when Screen-Space Ambient Occlusion (SSAO) should apply to this surface tag.
bool isAoEnabledForTag(float aoTag, int enableTreeAo, int enableGrassAo, int enableCropAo)
{
    if (aoTag < 0.16) return enableCropAo != 0;
    if (aoTag < 0.50) return enableGrassAo != 0;
    if (aoTag < 0.84) return enableTreeAo != 0;
    return true;
}

// Encodes surface AO tag from per-material foliage / grass / crop flags.
float encodeSurfaceAoTag(bool isCrop, bool isGrass, bool isTreeOrBush)
{
    if (isCrop) return AO_TAG_CROP;
    if (isGrass) return AO_TAG_GRASS;
    if (isTreeOrBush) return AO_TAG_TREE_BUSH;
    return AO_TAG_SOLID;
}
