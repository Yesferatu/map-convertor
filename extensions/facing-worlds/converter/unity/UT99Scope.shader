Shader "Unreal2Unity/Scope"
{
 Properties { _MainTex ("Sight", 2D) = "black" {} }
 SubShader {
  Tags {"Queue"="Overlay" "RenderType"="Transparent" "DisableBatching"="True"}
  Cull Off ZWrite Off ZTest Always
  Pass {
   CGPROGRAM
   #pragma vertex vert
   #pragma fragment frag
   #include "UnityCG.cginc"
   sampler2D _MainTex;
   struct Output {float4 pos:SV_POSITION; float2 uv:TEXCOORD0;};
   Output vert(appdata_base i) {
    Output o;
    o.pos=UnityObjectToClipPos(i.vertex);
    o.uv=i.texcoord.xy;
    return o;
   }
   fixed4 frag(Output i):SV_Target {
    float2 p=i.uv-.5;
    float r=length(p);
    clip(.5-r);
    float axisDistance=min(abs(p.x),abs(p.y));
    float dark=1-smoothstep(.45,.47,r);
    float mark=(1-smoothstep(.001,.002,axisDistance))*smoothstep(.006,.012,r);
    return fixed4(tex2D(_MainTex,i.uv).rgb*dark*(1-mark)+float3(.8,.13,.05)*(1-smoothstep(.001,.003,r)),1);
   }
   ENDCG
  }
 }
}
