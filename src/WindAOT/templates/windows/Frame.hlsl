struct Vertex
{
    float2 position : POSITION;
    float2 uv : TEXCOORD0;
};

struct Pixel
{
    float4 position : SV_POSITION;
    float2 uv : TEXCOORD0;
};

Pixel vertexMain(Vertex v)
{
    Pixel p;
    p.position = float4(v.position, 0, 1);
    p.uv = v.uv;
    return p;
}

Texture2D frame : register(t0);
SamplerState pointSampler : register(s0);

float4 pixelMain(Pixel p) : SV_TARGET
{
    return frame.Sample(pointSampler, p.uv);
}
