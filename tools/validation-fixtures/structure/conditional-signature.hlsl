#if MODE
float4 Shade(float2 uv) : SV_Target
#else
DECLARE_FRAGMENT(Shade, float2 uv)
#endif
{ float2 local = uv; return float4(local, 0, 1); }
