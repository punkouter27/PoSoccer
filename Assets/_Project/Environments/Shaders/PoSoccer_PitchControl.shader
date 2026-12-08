Shader "PoSoccer/PitchControl"
{
    Properties
    {
        _Opacity ("Opacity", Range(0, 1)) = 0.36
        _BlueColor ("Blue Color", Color) = (0.2, 0.5, 1, 1)
        _RedColor ("Red Color", Color) = (1, 0.25, 0.2, 1)
    }
    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
        }

        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off

        Pass
        {
            Name "PitchControlWebGL"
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
            };

            CBUFFER_START(UnityPerMaterial)
                half _Opacity;
                half4 _BlueColor;
                half4 _RedColor;
            CBUFFER_END

            float _AgentCount;
            float4 _AgentPosVel[16];
            float4 _AgentMeta[16];

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionCS = TransformWorldToHClip(posWS);
                OUT.worldPos = posWS.xy;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                int count = (int)_AgentCount;
                float blueScore = 0.0;
                float redScore = 0.0;
                float bestDist = 1e6;
                float secondDist = 1e6;

                [loop]
                for (int i = 0; i < 16; i++)
                {
                    if (i >= count) break;
                    float2 p = _AgentPosVel[i].xy;
                    float2 v = _AgentPosVel[i].zw;
                    float d = length(IN.worldPos - (p + v * 0.35));
                    float effSpeed = max(3.5, _AgentMeta[i].y * (0.7 + 0.3 * _AgentMeta[i].z));
                    float influence = exp(-(d / effSpeed) * 1.45);
                    if (_AgentMeta[i].x > 0.0) blueScore += influence;
                    else redScore += influence;

                    if (d < bestDist)
                    {
                        secondDist = bestDist;
                        bestDist = d;
                    }
                    else if (d < secondDist)
                    {
                        secondDist = d;
                    }
                }

                float total = blueScore + redScore + 1e-4;
                float control = (blueScore - redScore) / total;
                half3 col = control >= 0.0 ? _BlueColor.rgb : _RedColor.rgb;
                half alpha = (half)(saturate(abs(control) * 1.15) * _Opacity);

                float edge = 1.0 - smoothstep(0.0, 0.35, secondDist - bestDist);
                col = lerp(col, half3(1.0h, 1.0h, 1.0h), (half)(edge * 0.45));
                alpha = max(alpha, (half)(edge * _Opacity * 0.65));
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }
}
