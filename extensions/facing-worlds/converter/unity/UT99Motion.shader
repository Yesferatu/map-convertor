Shader "Unreal2Unity/Frame Motion"
{
 Properties {
  _MainTex ("Skin", 2D) = "white" {}
  _MotionMap ("Local displacements", 2D) = "black" {}
  _Cursor ("Weapon frame", Float) = 0
  _LoopRate ("Flag frames per second", Float) = 0
  _Offset ("Loop offset", Float) = 0
 }
 SubShader {
  Tags { "RenderType"="Opaque" "DisableBatching"="True" }
  Cull Off
  Pass {
   CGPROGRAM
   #pragma target 3.0
   #pragma vertex vert
   #pragma fragment frag
   #pragma multi_compile_instancing
   #include "UnityCG.cginc"
   sampler2D _MainTex, _MotionMap;
   float4 _MotionMap_TexelSize, _MainTex_ST;
   float _Cursor, _LoopRate, _Offset;
   struct Input {
    float4 pos:POSITION;
    float2 uv:TEXCOORD0;
    float2 lookup:TEXCOORD2;
    UNITY_VERTEX_INPUT_INSTANCE_ID
   };
   struct Output {
    float4 pos:SV_POSITION;
    float2 uv:TEXCOORD0;
    float3 local:TEXCOORD1;
    UNITY_VERTEX_OUTPUT_STEREO
   };
   Output vert(Input i) {
    UNITY_SETUP_INSTANCE_ID(i);
    Output o;
    UNITY_INITIALIZE_OUTPUT(Output,o);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    float f=_LoopRate>0 ? (_Time.y+_Offset)*_LoopRate : _Cursor;
    float2 sampleAt=float2(i.lookup.x, frac((floor(f)+.5)*_MotionMap_TexelSize.y));
    float3 a=tex2Dlod(_MotionMap,float4(sampleAt,0,0)).xyz;
    sampleAt.y=frac(sampleAt.y+_MotionMap_TexelSize.y);
    float3 b=tex2Dlod(_MotionMap,float4(sampleAt,0,0)).xyz;
    i.pos.xyz+=lerp(a,b,frac(f));
    o.pos=UnityObjectToClipPos(i.pos);
    o.uv=TRANSFORM_TEX(i.uv,_MainTex);
    o.local=i.pos.xyz;
    return o;
   }
   half4 frag(Output i):SV_Target {
    float3 n=normalize(cross(ddx(i.local),ddy(i.local)));
    float diffuse=abs(dot(n,normalize(float3(.28,.86,.45))));
    float shade=_LoopRate>0 ? .57+.59*diffuse : .63+.39*diffuse;
    return half4(tex2D(_MainTex,i.uv).rgb*shade,1);
   }
   ENDCG
  }
 }
}
