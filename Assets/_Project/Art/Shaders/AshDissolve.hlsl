#ifndef SPELLMITE_ASH_DISSOLVE_INCLUDED
#define SPELLMITE_ASH_DISSOLVE_INCLUDED

// Keep the gradient hash, frequencies and wave range in sync with AshDissolveField.cs.
float AshGradient(float3 cell, float3 offset)
{
    float hash = dot(cell, float3(103, 113, 137));
    hash -= floor((hash + 0.25) / 289.0) * 289.0;
    hash = (34.0 * hash + 1.0) * hash;
    hash -= floor((hash + 0.25) / 289.0) * 289.0;
    hash -= floor(hash / 16.0) * 16.0;
    float u = hash < 8.0 ? offset.x : offset.y;
    float v = hash < 4.0 ? offset.y : (hash == 12.0 || hash == 14.0 ? offset.x : offset.z);
    float signU = 1.0 - 2.0 * fmod(hash, 2.0);
    float signV = 1.0 - 2.0 * fmod(floor(hash * 0.5), 2.0);
    return signU * u + signV * v;
}

float AshPerlin(float3 p)
{
    float3 cell = floor(p);
    float3 f = p - cell;
    float3 t = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    float x00 = lerp(AshGradient(cell, f), AshGradient(cell + float3(1, 0, 0), f - float3(1, 0, 0)), t.x);
    float x10 = lerp(AshGradient(cell + float3(0, 1, 0), f - float3(0, 1, 0)), AshGradient(cell + float3(1, 1, 0), f - float3(1, 1, 0)), t.x);
    float x01 = lerp(AshGradient(cell + float3(0, 0, 1), f - float3(0, 0, 1)), AshGradient(cell + float3(1, 0, 1), f - float3(1, 0, 1)), t.x);
    float x11 = lerp(AshGradient(cell + float3(0, 1, 1), f - float3(0, 1, 1)), AshGradient(cell + 1.0, f - 1.0), t.x);
    return lerp(lerp(x00, x10, t.y), lerp(x01, x11, t.y), t.z);
}

float AshThreshold(float3 p)
{
    float grain = AshPerlin(p * 11.0) * 0.68 + AshPerlin(p * 39.0) * 0.32;
    float height = saturate(dot(p, _DissolveWave.xyz) + _DissolveWave.w);
    return 0.015 + height * 0.75 + saturate(grain * 0.65 + 0.5) * 0.22;
}

float3 AshDisplacement(float3 p)
{
    if (_DissolveAmount <= 0.0 || _DissolveAmount >= 1.0) return 0.0;
    float edge = saturate(1.0 - abs(AshThreshold(p) - _DissolveAmount) / _DissolveWind.w);
    return _DissolveWind.xyz * (edge * edge);
}

float AshClip(float3 p)
{
    if (_DissolveAmount <= 0.0) return 1.0;
    float distanceToEdge = AshThreshold(p) - _DissolveAmount;
    clip(distanceToEdge);
    return distanceToEdge;
}

#endif
