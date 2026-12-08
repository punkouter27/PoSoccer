Shader "PoSoccer/RadianceGI"
{
    Properties
    {
        _Intensity ("Intensity", Range(0, 2)) = 0.65
        _AmbientBounce ("Ambient Bounce", Color) = (0.04, 0.08, 0.06, 1)
    }
    SubShader
    {
        Tags
        {
            "Queue" = "Transparent+1"
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
        }

        Blend One One
        Cull Off
        ZWrite Off

        Pass
        {
            Name "RadianceGI2D"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 worldPos : TEXCOORD0;
                float2 uv : TEXCOORD1;
            };

            CBUFFER_START(UnityPerMaterial)
                half _Intensity;
                half4 _AmbientBounce;
            CBUFFER_END

            // Up to 16 dynamic 2D emitters (MegaLights / Lumen-Lite style analytical bounce):
            // _LightPosRad[i] = (worldX, worldY, radius, beamFalloff)
            // _LightColorInt[i] = (r, g, b, intensity)
            float _LightCount;
            float4 _LightPosRad[16];
            float4 _LightColorInt[16];
            float4 _PitchBounds; // (halfW, halfH, time, goalPulse)

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionCS = TransformWorldToHClip(posWS);
                OUT.worldPos = posWS.xy;
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                int count = (int)_LightCount;
                half3 radiance = _AmbientBounce.rgb * 0.25h;

                // Analytical multi-bounce 2D irradiance + soft radial cascade approximation.
                [loop]
                for (int i = 0; i < 16; i++)
                {
                    if (i >= count) break;
                    float2 delta = IN.worldPos - _LightPosRad[i].xy;
                    float radius = max(0.5, _LightPosRad[i].z);
                    float distSq = dot(delta, delta);
                    float normDist = sqrt(distSq) / radius;

                    // Soft dual-lobe falloff: tight specular core + wide diffuse GI bounce.
                    float core = exp(-normDist * normDist * 3.2);
                    float bounce = 1.0 / (1.0 + normDist * normDist * 2.4);
                    float atten = lerp(bounce, core, saturate(_LightPosRad[i].w)) * saturate(1.0 - normDist * 0.65);

                    // Subtle volumetric floodlight cookie ripple for corner stadium towers (first 4 lights).
                    if (i < 4)
                    {
                        float angle = atan2(delta.y, delta.x);
                        float shafts = 0.86 + 0.14 * sin(angle * 7.0 + _PitchBounds.z * 0.35 + (float)i * 1.7);
                        atten *= shafts;
                    }

                    radiance += (half3)_LightColorInt[i].rgb * (half)(_LightColorInt[i].w * atten);
                }

                // Softly fade GI at extreme outer margin so edges never show hard quad seams.
                float2 edge = abs(IN.uv * 2.0 - 1.0);
                float edgeMask = saturate(1.0 - smoothstep(0.88, 1.0, max(edge.x, edge.y)));

                half3 outCol = radiance * _Intensity * (half)edgeMask;
                return half4(outCol, 1.0h);
            }
            ENDHLSL
        }
    }
}
