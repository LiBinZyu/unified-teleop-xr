Shader "Record3D/StereoWindow"
{
    Properties
    {
        [NoScaleOffset] _VideoTex ("Stereo video (left / right)", 2D) = "black" {}
        [HideInInspector] _UseStereo ("Use Stereo", Float) = 1
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "TransparentCutout" "Queue" = "AlphaTest" }
        Cull Off
        ZWrite On

        Pass
        {
            Name "StereoAperture"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_VideoTex);
            SAMPLER(sampler_VideoTex);
            CBUFFER_START(UnityPerMaterial)
                float4 _VideoTex_TexelSize;
                float4x4 _ApertureToWorld;
                float2 _ApertureSize;
                float _UseStereo;
            CBUFFER_END

            struct Attributes
            {
                uint vertexID : SV_VertexID;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                // (0, 1, 2), (3, 2, 1)
                uint corner = input.vertexID < 3 ? input.vertexID : 6 - input.vertexID;
                output.uv = float2(corner & 1, corner >> 1);
                float2 aperture = (output.uv - 0.5) * _ApertureSize;
                output.position = TransformWorldToHClip(mul(_ApertureToWorld, float4(aperture, 0, 1)).xyz);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 normalWS = mul((float3x3)_ApertureToWorld, float3(0, 0, -1));
                float3 centerWS = mul(_ApertureToWorld, float4(0, 0, 0, 1)).xyz;
                clip(dot(normalWS, GetCameraPositionWS() - centerWS));

                float2 uv = input.uv;
                float halfTexel = 0.5 * _VideoTex_TexelSize.x;
                float x = clamp(uv.x * 0.5, halfTexel, 0.5 - halfTexel);
                float eyeOffset = _UseStereo > 0.5 ? 0.5 * unity_StereoEyeIndex : 0.0;
                half3 video = SAMPLE_TEXTURE2D(_VideoTex, sampler_VideoTex, float2(x + eyeOffset, uv.y)).rgb;
                return half4(video, 1);
            }
            ENDHLSL
        }
    }
}
