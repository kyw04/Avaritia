// 전체 화면 이미지에 씌우는 원형 화면 전환용 UI 셰이더.
// _Progress 0이면 전부 검정, 1이면 전부 열림. 원은 화면 중앙 고정이고 비율을 보정한 정원이다.
// _Softness(화면 높이 기준)만큼 경계가 부드럽게 흐려진다. 전체 화면 전용이라 UV 대신 화면 좌표를 쓴다(스프라이트 없는 Image는 UV가 0이라서).
Shader "Avaritia/IrisTransition"
{
    Properties
    {
        // Image가 항상 _MainTex를 넣으므로 선언만 해 둔다(경고 방지). 셰이더에서는 쓰지 않는다.
        [HideInInspector] _MainTex ("Sprite", 2D) = "white" {}
        _Progress ("Progress", Range(0, 1)) = 1
        _Softness ("Softness", Float) = 0.15
        _Color ("Color", Color) = (0, 0, 0, 1)
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" "PreviewType" = "Plane" }
        Cull Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            half4 _Color;
            float _Progress;
            float _Softness;

            Varyings vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                return output;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float aspect = _ScreenParams.x / _ScreenParams.y;
                float2 uv = i.positionCS.xy / _ScreenParams.xy;
                float2 p = (uv - 0.5) * float2(aspect, 1);   // 높이 기준 거리
                float dist = length(p);
                float maxR = length(float2(aspect * 0.5, 0.5)) + _Softness;
                float r = lerp(-_Softness, maxR, _Progress);
                float a = smoothstep(r, r + _Softness, dist);
                return half4(_Color.rgb, _Color.a * a);
            }
            ENDHLSL
        }
    }
}
