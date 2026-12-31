Shader "Unreal2Unity/Torch Particles"
{
    Properties
    {
        _Intensity ("Brightness", Range(0,2)) = 0.78
        _Drift ("Tip sway", Range(0,0.18)) = 0.085
    }
    SubShader
    {
        Tags { "Queue"="Transparent+5" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Cull Off Lighting Off ZWrite Off ZTest LEqual Blend SrcAlpha One
        ColorMask RGB
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            float _Intensity, _Drift;
            struct Attributes
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 pos : SV_POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            Varyings vert(Attributes v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                Varyings o;
                UNITY_INITIALIZE_OUTPUT(Varyings,o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos=UnityObjectToClipPos(v.vertex);
                o.color=v.color;
                o.uv=v.uv;
                return o;
            }
            half4 frag(Varyings i) : SV_Target
            {
                float y=saturate(i.uv.y);
                float phase=y*9.0-_Time.y*5.4+i.color.a*4;
                float x=abs(i.uv.x-.5+_Drift*y*(sin(phase)+.42*sin(2.17*phase)));
                float width=.032+.312*(1-y*y)*smoothstep(0,.23,y);
                float edge=1-smoothstep(width*.2,width,x);
                float glow=1-smoothstep(0,.47,x);
                float fade=smoothstep(0,.16,y)*(1-smoothstep(.51,1,y));
                float core=(1-smoothstep(0,.16,x))*(1-smoothstep(.2,.68,y));
                half3 rgb=lerp(i.color.rgb,half3(1,.88,.69),core*.32);
                return half4(rgb,_Intensity*i.color.a*fade*(.81*edge+.19*glow));
            }
            ENDCG
        }
    }
}
