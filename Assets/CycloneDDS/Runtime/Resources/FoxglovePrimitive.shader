Shader "CycloneDDS/Foxglove Primitive"
{
    Properties
    {
        [MainColor] _SceneColor ("Color (RGBA)", Color) = (0.6981132, 0.6981132, 0.6981132, 1)
        [MainTexture] _MainTex ("Main Texture (RGBA)", 2D) = "white" {}
        _FresnelColor ("Fresnel Color (RGBA)", Color) = (1, 1, 1, 1)
        _FresnelPower ("Fresnel Power", Range(0.1, 10)) = 2
        _EndScales ("End Scales", Vector) = (1, 1, 0, 0)
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Cull Back

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D(_MainTex);
        SAMPLER(sampler_MainTex);

        CBUFFER_START(UnityPerMaterial)
            float4 _SceneColor;
            float4 _MainTex_ST;
            float4 _FresnelColor;
            float4 _EndScales;
            float _FresnelPower;
        CBUFFER_END

        struct Attributes
        {
            float3 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float2 uv : TEXCOORD0;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            half3 normalWS : TEXCOORD1;
            float2 uv : TEXCOORD2;
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings Vert(Attributes input)
        {
            Varyings output = (Varyings)0;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

            // Preserve Foxglove cylinder/cone end scaling.
            float t = saturate(input.positionOS.y * 0.5 + 0.5);
            float scale = lerp(_EndScales.x, _EndScales.y, t);
            float slope = 0.5 * (_EndScales.y - _EndScales.x);
            slope *= step(abs(input.positionOS.y), 1.0);
            float3 normalOS = input.normalOS;
            normalOS.y = scale * normalOS.y - slope * dot(input.positionOS.xz, normalOS.xz);
            if (dot(normalOS, normalOS) < 1e-8)
                normalOS = input.normalOS;
            input.positionOS.xz *= scale;

            output.positionWS = TransformObjectToWorld(input.positionOS);
            output.positionCS = TransformWorldToHClip(output.positionWS);
            output.normalWS = TransformObjectToWorldNormal(normalOS);
            output.uv = TRANSFORM_TEX(input.uv, _MainTex);
            return output;
        }

        half4 EvaluateColor(Varyings input)
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            half4 tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv);
            half3 N = normalize(input.normalWS);
            half3 V = GetWorldSpaceNormalizeViewDir(input.positionWS);
            half fresnel = pow(1.0h - saturate(dot(N, V)), max(_FresnelPower, 0.1));

            half3 rgb = lerp(tex.rgb * _SceneColor.rgb, _FresnelColor.rgb, fresnel);
            half alpha = tex.a * saturate(lerp(_SceneColor.a, _FresnelColor.a, fresnel));
            // Fully transparent texels must not occlude other geometry.
            clip(alpha - 0.001h);
            return half4(rgb, alpha);
        }

        half4 FragDepth(Varyings input) : SV_Target
        {
            EvaluateColor(input);
            return 0;
        }

        half4 FragColor(Varyings input) : SV_Target
        {
            return EvaluateColor(input);
        }
        ENDHLSL

        // URP draws SRPDefaultUnlit before UniversalForward in its default
        // transparent DrawObjects pass. Do not tag this as DepthOnly.
        Pass
        {
            Name "DepthPrepass"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragDepth
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "FresnelUnlit"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            ZTest Equal

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragColor
            #pragma multi_compile_instancing
            ENDHLSL
        }
    }
}
