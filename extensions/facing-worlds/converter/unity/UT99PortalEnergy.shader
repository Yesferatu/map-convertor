Shader "Unreal2Unity/Portal Energy"
{
    Properties
    {
        _Tint ("Team color", Color) = (1,.08,.02,1)
        _Strength ("Brightness", Range(0,2)) = 1
        _Phase ("Arrival phase", Range(0,1)) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent+12" "RenderType"="Transparent" "DisableBatching"="True" "IgnoreProjector"="True" }
        Cull Off ZWrite Off ZTest LEqual Blend One One
        Offset -1, -1
        ColorMask RGB
        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            half4 _Tint;
            float _Strength, _Phase;
            struct Input {
                float4 vertex:POSITION;
                float3 uv:TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Output {
                float4 pos:SV_POSITION;
                float3 uv:TEXCOORD0;
                float3 local:TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            Output vert(Input v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                Output o;
                UNITY_INITIALIZE_OUTPUT(Output,o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.uv=v.uv;
                o.local=v.vertex.xyz;
                if(v.uv.z<.5) {
                    float3 view=UnityObjectToViewPos(float3(0,0,0));
                    view.xy+=v.uv.xy*float2(1.42,1.02);
                    o.pos=mul(UNITY_MATRIX_P,float4(view,1));
                } else o.pos=UnityObjectToClipPos(v.vertex);
                return o;
            }
            float hash21(float2 p)
            {
                float3 h=frac(p.xyx*float3(.1031,.1030,.0973));
                h+=dot(h,h.yzx+33.33);
                return frac((h.x+h.y)*h.z);
            }
            float cloud(float2 p)
            {
                float2 n=floor(p),f=frac(p);
                f=f*f*(3-2*f);
                return lerp(lerp(hash21(n),hash21(n+float2(1,0)),f.x),
                            lerp(hash21(n+float2(0,1)),hash21(n+1),f.x),f.y);
            }
            half4 frag(Output i):SV_Target
            {
                float t=_Time.y;
                float pulse=.9+.1*sin(6.7*t);
                if(i.uv.z>1.5) {
                    float phase=saturate(_Phase);
                    float u=i.uv.x;
                    float y=i.uv.y+.05*sin(u*18.84956+phase*5)-phase*1.2;
                    float d=abs(frac(y*2.55+.5)-.5);
                    float rim=(1-smoothstep(.014,.068,d))+.24*exp2(-18*d);
                    float2 sparkPos=float2(frac(u*9-phase*.7)-.5,frac(y*1.8+sin(6.283185*u))-.5);
                    float flare=exp2(-28*length(sparkPos))+.36*exp2(-90*min(abs(sparkPos.x),abs(sparkPos.y))-15*length(sparkPos));
                    float gleam=pow(saturate(.5+.5*cos(u*31.415927+phase*9)),4);
                    float envelope=(1-smoothstep(.25,1,phase))*(1-smoothstep(.6,1.45,abs(i.uv.y)));
                    float3 rays=lerp(float3(.055,.13,.78),float3(.9,.94,1),gleam)*rim;
                    return half4((rays+float3(.46,.67,1)*flare*3)*envelope*_Strength,0);
                }
                if(i.uv.z>.5) {
                    float3 p=i.local;
                    float distanceFade=1-smoothstep(.3,2.8,length(p.xz));
                    float y=p.y-.06;
                    float bands=exp2(-57*(y-.11)*(y-.11))+.44*exp2(-390*(y+.11)*(y+.11))+
                                .26*exp2(-500*(y+.19)*(y+.19));
                    float wash=.68*exp2(-3.8*y*y)+.64*bands;
                    return half4(_Tint.rgb*(wash*distanceFade*pulse*_Strength),0);
                }
                float2 p=i.uv.xy*float2(1.42,1.02);
                float r=length(p);
                float angle=atan2(p.y,p.x+.00001);
                float a=angle+4*r-t*3.9;
                float2 spin=float2(cos(a),sin(a))*r;
                float haze=cloud(spin*6+t*.43)*.65+cloud(spin*16-t*.58)*.35;
                float smoke=smoothstep(.26,.87,haze)*(1-smoothstep(.09,.63,r));
                float streak=.72*exp2(-47*abs(p.y))*(1-smoothstep(.09,1.15,abs(p.x)));
                float arc=abs(r-.105-.034*sin(a*2+1.5)-.064*(haze-.5));
                float core=exp2(-61*arc)*smoothstep(-.52,.45,cos(2*a));
                float sparks=pow(saturate(.5+.5*cos(3*a+4*haze)),9)*exp2(-17*abs(r-.127));
                float glow=1.45*exp2(-6*r)+.65*smoke+streak+1.5*exp2(-29*arc);
                float3 rgb=_Tint.rgb*glow*pulse+float3(1,.94,.85)*(core*2+sparks);
                return half4(rgb*_Strength,0);
            }
            ENDCG
        }
    }
}
