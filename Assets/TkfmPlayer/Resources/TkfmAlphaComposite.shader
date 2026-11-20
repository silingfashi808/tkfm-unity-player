// 运行时双贴图合成：游戏 CG/粒子的材质是 _MainTex(RGB) × _AlphaTex(灰度掩码)，
// 导出端在 alpha_png/ 里预合成为 straight RGBA；设备端自解析管线没有 alpha_png，
// 只能运行时现合成。本 shader 只做这一件事：rgb 取 _MainTex，a 取 _AlphaTex 的亮度。
//
// 亮度系数与 Pillow Image.convert('L') 一致（ITU-R 601-2 luma），保证与导出端
// alpha_png/*.png 逐像素同口径；alpha 贴图本身是灰度时任何通道都等价。
Shader "Tkfm/AlphaComposite"
{
    Properties
    {
        _MainTex ("RGB", 2D) = "white" {}
        _AlphaTex ("Alpha Mask", 2D) = "white" {}
    }
    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always
        Lighting Off
        Blend Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            sampler2D _AlphaTex;

            fixed4 frag (v2f_img i) : SV_Target
            {
                float3 rgb = tex2D(_MainTex, i.uv).rgb;
                float  a   = dot(tex2D(_AlphaTex, i.uv).rgb, float3(0.299, 0.587, 0.114));
                return fixed4(rgb, a);
            }
            ENDCG
        }
    }
    Fallback Off
}
