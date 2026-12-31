vec3 acesFilm(vec3 x)
{
    const float a = 2.51;
    const float b = 0.03;
    const float c = 2.43;
    const float d = 0.59;
    const float e = 0.14;
    vec3 mapped = clamp((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0);
    // Gentle UE5-style highlight desaturation (FilmShoulder / RRT gamut rolloff) prevents neon clipping without washing warm skin pale!
    float luma = dot(mapped, vec3(0.2126, 0.7152, 0.0722));
    float hiRoll = smoothstep(0.74, 1.0, luma) * 0.14;
    return mix(mapped, vec3(luma), hiRoll);
}

vec3 srgbToLinear(vec3 c)
{
    return pow(max(c, vec3(0.0)), vec3(2.2));
}

vec3 linearToSrgb(vec3 c)
{
    return pow(max(c, vec3(0.0)), vec3(1.0 / 2.2));
}
