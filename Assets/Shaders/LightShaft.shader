// Dust lit up in a beam of sunlight from a skylight: an additive box that fades at its ends and edges
// and near the camera, so standing in the beam doesn't wash out the screen.
Shader "Warehouse/LightShaft"
{
    Properties
    {
        _Tint ("Tint", Color) = (1, 0.86, 0.62, 1)
        _Strength ("Strength", Float) = 0.09
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+10" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Blend One One
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
                half _Strength;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 local : TEXCOORD0;      // -0.5..0.5 inside the unit box
                float xFace : TEXCOORD1;
                float3 positionWS : TEXCOORD2;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.local = v.positionOS.xyz;
                o.xFace = abs(v.normalOS.x) > 0.5 ? 1.0 : 0.0;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float along = i.local.y + 0.5;                              // 0 at the floor end, 1 at the skylight
                float d = distance(i.positionWS, GetCameraPositionWS());
                float nearFade = smoothstep(1.0, 6.0, d);
                float ends = smoothstep(0.0, 0.35, along) * smoothstep(1.0, 0.8, along);
                float across = lerp(abs(i.local.x) * 2.0, abs(i.local.z) * 2.0, i.xFace);
                float sides = 1.0 - smoothstep(0.2, 1.0, across);
                return half4(_Tint.rgb * _Strength * nearFade * ends * sides, 0);
            }
            ENDHLSL
        }
    }
}
