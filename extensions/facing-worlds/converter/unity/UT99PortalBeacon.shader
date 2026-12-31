Shader "Unreal2Unity/Portal Beacon"
{
    Properties
    {
        _Tint ("Route color", Color) = (0.04,0.84,1,1)
        _Strength ("Intensity", Range(0,2)) = 1
        _Speed ("Flow speed", Range(0,2)) = 1
    }
    SubShader
    {
        Tags { "Queue"="Transparent+10" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Cull Off ZWrite Off ZTest LEqual Blend One One
        ColorMask RGB
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            half4 _Tint;
            float _Strength, _Speed;
            struct Input
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Output
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            Output vert(Input v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                Output o;
                UNITY_INITIALIZE_OUTPUT(Output,o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos=UnityObjectToClipPos(v.vertex);
                o.uv=v.uv;
                return o;
            }
            float band(float x,float width)
            {
                return 1.0-smoothstep(width,width+max(fwidth(x),0.0015),abs(x));
            }
            half4 frag(Output i) : SV_Target
            {
                float t=_Time.y*_Speed;
                float2 q=i.uv;
                float r=length(q);
                float a=atan2(q.y,q.x+0.000001);
                float dash=smoothstep(0.02,0.22,cos(16.0*a-t*2.0));
                float ring=band(r-.81,.018)+band(r-.66,.008)+dash*band(r-.735,.027);
                float ripple=frac(t*.55);
                float glow=.29*exp2(-18.0*abs(r-.78))+.17*saturate(1.0-r);
                float inner=band(r-.64*ripple,.012)*sin(ripple*3.14159);
                float floorLight=(ring+glow+.48*inner)*(1.0-smoothstep(.86,.99,r));
                float h=q.y-2.0;
                float u=q.x;
                float cell=abs(frac(u*8.0)-.5);
                float chevron=band(frac(h*2.55-t*.84)+cell*.39-.69,.048)
                               *(1.0-smoothstep(.30,.38,cell));
                float sweep=pow(saturate(.5+.5*cos((u*3.0-h*.85+t*.28)*6.283185)),7.0);
                float lane=floor(u*48.0);
                float spark=frac(h*.89-t*.39+frac(lane*0.618034)*7.0);
                float sparks=band(frac(u*48.0)-.5,.034)*band(spark-.5,.010);
                float fade=(1.0-smoothstep(.60,1.0,h))*smoothstep(0.0,.07,h);
                float lift=fade*(.034+.12*sweep+.47*chevron+.59*sparks);
                float light=q.y>1.5 ? lift : floorLight;
                half3 rgb=(_Tint.rgb*light+.27*light*light*light)*_Strength;
                return half4(rgb,0);
            }
            ENDCG
        }
    }
}
