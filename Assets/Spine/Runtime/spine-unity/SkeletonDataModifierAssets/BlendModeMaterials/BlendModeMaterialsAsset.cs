/******************************************************************************
 * Spine Runtimes License Agreement
 * Last updated January 1, 2020. Replaces all prior versions.
 *
 * Copyright (c) 2013-2020, Esoteric Software LLC
 *
 * Integration of the Spine Runtimes into software or otherwise creating
 * derivative works of the Spine Runtimes is permitted under the terms and
 * conditions of Section 2 of the Spine Editor License Agreement:
 * http://esotericsoftware.com/spine-editor-license
 *
 * Otherwise, it is permitted to integrate the Spine Runtimes into software
 * or otherwise create derivative works of the Spine Runtimes (collectively,
 * "Products"), provided that each user of the Products must obtain their own
 * Spine Editor license and redistribution of the Products in any form must
 * include this license and copyright notice.
 *
 * THE SPINE RUNTIMES ARE PROVIDED BY ESOTERIC SOFTWARE LLC "AS IS" AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL ESOTERIC SOFTWARE LLC BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES,
 * BUSINESS INTERRUPTION, OR LOSS OF USE, DATA, OR PROFITS) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF
 * THE SPINE RUNTIMES, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 *****************************************************************************/

using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

using Spine;
using Spine.Unity;

namespace Spine.Unity {
	[CreateAssetMenu(menuName = "Spine/SkeletonData Modifiers/Blend Mode Materials", order = 200)]
	public class BlendModeMaterialsAsset : SkeletonDataModifierAsset {
		public Material multiplyMaterialTemplate;
		public Material screenMaterialTemplate;
		public Material additiveMaterialTemplate;

		public bool applyAdditiveMaterial = true;

		public override void Apply (SkeletonData skeletonData) {
			ApplyMaterials(skeletonData, multiplyMaterialTemplate, screenMaterialTemplate, additiveMaterialTemplate, applyAdditiveMaterial);
		}

		public static void ApplyMaterials (SkeletonData skeletonData, Material multiplyTemplate, Material screenTemplate, Material additiveTemplate, bool includeAdditiveSlots) {
			if (skeletonData == null) throw new ArgumentNullException("skeletonData");

			using (var materialCache = new AtlasMaterialCache()) {
				var entryBuffer = new List<Skin.SkinEntry>();
				var slotsItems = skeletonData.Slots.Items;
				for (int slotIndex = 0, slotCount = skeletonData.Slots.Count; slotIndex < slotCount; slotIndex++) {
					var slot = slotsItems[slotIndex];
					if (slot.blendMode == BlendMode.Normal) continue;
					if (!includeAdditiveSlots && slot.blendMode == BlendMode.Additive) continue;

					entryBuffer.Clear();
					foreach (var skin in skeletonData.Skins)
						skin.GetAttachments(slotIndex, entryBuffer);

					Material templateMaterial = null;
					switch (slot.blendMode) {
						case BlendMode.Multiply:
							templateMaterial = multiplyTemplate;
							break;
						case BlendMode.Screen:
							templateMaterial = screenTemplate;
							break;
						case BlendMode.Additive:
							templateMaterial = additiveTemplate;
							break;
					}
					if (templateMaterial == null) continue;

					foreach (var entry in entryBuffer) {
						var renderableAttachment = entry.Attachment as IHasRendererObject;
						if (renderableAttachment != null) {
							renderableAttachment.RendererObject = materialCache.CloneAtlasRegionWithMaterial((AtlasRegion)renderableAttachment.RendererObject, templateMaterial);
						}
					}
				}

			}
			//attachmentBuffer.Clear();
		}

		class AtlasMaterialCache : IDisposable {
			readonly Dictionary<KeyValuePair<AtlasPage, Material>, AtlasPage> cache = new Dictionary<KeyValuePair<AtlasPage, Material>, AtlasPage>();

			/// <summary>Creates a clone of an AtlasRegion that uses different Material settings, while retaining the original texture.</summary>
			public AtlasRegion CloneAtlasRegionWithMaterial (AtlasRegion originalRegion, Material materialTemplate) {
				var newRegion = originalRegion.Clone();
				newRegion.page = GetAtlasPageWithMaterial(originalRegion.page, materialTemplate);
				return newRegion;
			}

			AtlasPage GetAtlasPageWithMaterial (AtlasPage originalPage, Material materialTemplate) {
				if (originalPage == null) throw new ArgumentNullException("originalPage");

				AtlasPage newPage = null;
				var key = new KeyValuePair<AtlasPage, Material>(originalPage, materialTemplate);
				cache.TryGetValue(key, out newPage);

				if (newPage == null) {
					newPage = originalPage.Clone();
					var originalMaterial = originalPage.rendererObject as Material;
					var newMaterial = new Material(materialTemplate) {
						name = originalMaterial.name + " " + materialTemplate.name,
						mainTexture = originalMaterial.mainTexture
					};
					/* 【Bug2 2026-11-20，游戏补丁复刻】天下布魔给 spine-unity 打了官方没有的补丁：
					 * BlendMode 克隆时把原材质的 _AlphaTex 一并拷进克隆材质
					 * （disasm 0x4414bd0-0x4414c1c：get_mainTexture→set_mainTexture→
					 * HasProperty("_AlphaTex")→GetTexture→SetTexture）。
					 * stock 3.8 只拷 mainTexture —— 游戏的 CG 材质是双贴图
					 * （_MainTex=RGB + _AlphaTex=灰度掩码，shader 无条件 tex2D(_AlphaTex) 采样），
					 * 克隆丢掩码后 alpha 回落 shader 默认白=1：
					 * cg11542 的 Light2（5002² 全屏 Additive、RGB 纯白、掩码均值 0.03）以
					 * Blend One One 每像素 +1 → 整屏饱和纯白（软件渲染对账 6.28%→100% 白）。
					 * 前提：本工程 4 个 spine shader 已加 _AlphaTex 属性（见同批 shader 修改）。
					 * 【编辑器注意】门槛用 GetTexture 判空而不是 HasProperty：bundle 的 blob shader
					 * 在编辑器上没有属性表（HasProperty 恒 false），但 m_TexEnvs 序列化数据
					 * 仍可经 GetTexture 读到（CgPage 侧同款实证）。 */
					var clonedAlpha = originalMaterial.GetTexture("_AlphaTex");
					if (clonedAlpha != null)
						newMaterial.SetTexture("_AlphaTex", clonedAlpha);
					newPage.rendererObject = newMaterial;
					cache.Add(key, newPage);
				}

				return newPage;
			}

			public void Dispose () {
				cache.Clear();
			}
		}

	}

}
