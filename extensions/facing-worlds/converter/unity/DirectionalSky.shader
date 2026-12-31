Shader "Unreal2Unity/DirectionalSky" {
 Properties {
  _MainTex ("Texture", 2D) = "white" {}
  _World ("World space", Float) = 0
  _SolidSkyCull ("Hide rear faces on solid sky meshes", Range(0,1)) = 1
  _Pan ("Scroll speed", Vector) = (0,0,0,0)
  _Add ("Additive", Float) = 0
  _Clip ("Cutout", Float) = 0
  _Flame ("Taper flame card", Range(0,1)) = 0
  _Rate ("Sky rotation rate", Vector) = (0,0,0,0)
  _Motion ("Animate sky", Float) = 0
  _Frames ("Animation frames", Float) = 1
  _FPS ("Frames per second", Float) = 12
  [HideInInspector] _Src ("Source", Float) = 1
  [HideInInspector] _Dst ("Destination", Float) = 10
 }
 SubShader {
  Tags { "Queue"="Transparent-490" "RenderType"="Transparent" "DisableBatching"="True" }
  Cull Off ZWrite Off ZTest LEqual Blend [_Src] [_Dst]
  Pass {
   CGPROGRAM
   #pragma vertex vert
   #pragma fragment frag
   #pragma multi_compile_instancing
   #include "UnityCG.cginc"
   sampler2D _MainTex;
   float _SolidSkyCull, _Src, _Dst;
   float _Motion, _World, _Add, _Clip, _Flame, _Frames, _FPS;
   float4 _Rate, _Pan, _MainTex_ST, _MainTex_TexelSize;
   struct InputVertex { float4 vertex:POSITION; float3 normal:NORMAL; float2 uv:TEXCOORD0; float2 panel:TEXCOORD1; UNITY_VERTEX_INPUT_INSTANCE_ID };
   struct Varyings { float4 pos:SV_POSITION; float2 uv:TEXCOORD0; float2 panel:TEXCOORD1; float facing:TEXCOORD2; UNITY_VERTEX_OUTPUT_STEREO };
   float2 turn(float2 v, float angle){
    float s,c;
    sincos(angle,s,c);
    return float2(c*v.x-s*v.y,s*v.x+c*v.y);
   }
   Varyings vert(InputVertex v){
    UNITY_SETUP_INSTANCE_ID(v);
    Varyings o;
    UNITY_INITIALIZE_OUTPUT(Varyings,o);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    o.uv=TRANSFORM_TEX(v.uv,_MainTex); o.panel=v.panel;
    o.facing=1.0;
    if (_World>0.5) o.pos=UnityObjectToClipPos(v.vertex);
    else {
     // BSP sky vertices are relative to the SkyZoneInfo origin, including in VR.
     // Keep both sides of additive, cutout and modulated panels.
     if (_SolidSkyCull>0.5 && _Add<0.5 && _Clip<0.5 && _Src<1.5 && _Dst>9.5)
      o.facing=0.00001-dot(v.normal,v.vertex.xyz);
     float3 d=mul((float3x3)unity_ObjectToWorld,v.vertex.xyz);
     float rate=_Time.y*_Motion*6.2831853/65536.0;
     d.zx=turn(d.zx,-_Rate.y*rate);
     d.zy=turn(d.zy,-_Rate.x*rate);
     d.xy=turn(d.xy,_Rate.z*rate);
     o.pos=mul(UNITY_MATRIX_P,float4(mul((float3x3)UNITY_MATRIX_V,d),1.0));
     #if defined(UNITY_REVERSED_Z)
       o.pos.z=0;
     #else
       o.pos.z=o.pos.w;
     #endif
    }
    return o;
   }
   fixed4 frag(Varyings i):SV_Target{
    clip(i.facing);
    float2 uv=i.uv + frac(_Pan.xy * _Time.y);
    if (_Frames>1.5) {
     float frame=fmod(floor(_Time.y*_FPS),_Frames);
     float pad=min(.45,_MainTex_TexelSize.y*_Frames);
     uv.y=(clamp(frac(uv.y),pad,1-pad)+_Frames-1-frame)/_Frames;
    }
    fixed4 c=tex2D(_MainTex,uv);
    if (_Clip>.5) clip(c.a-.5);
    if (_Flame>0) {
     float height=saturate(i.panel.y);
     float t=_Time.y;
     float drift=sin(height*11-t*4)*.05+sin(height*23-t*7)*.025;
     float x=abs(i.panel.x-.5+drift*height);
     float edge=x+height*height*.38;
     float mask=(1-smoothstep(.24,.5,edge))*(1-smoothstep(.68,1,height));
     c.rgb*=lerp(1,mask,_Flame);
    }
    return fixed4(c.rgb,1-_Add);
   }
   ENDCG
  }
 }
}
