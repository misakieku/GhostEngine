"C:\Users\Misaki\Downloads\Documents\Presentation\Radiance Caching for real-time Global Illumination (SIGGRAPH 2021).pdf"
"C:\Users\Misaki\Downloads\Documents\Presentation\nielsen-scaling-realtime-global-illumination-across-every-device.pdf"
"C:\Users\Misaki\Downloads\Documents\Presentation\SOUSA_SIGGRAPH_2025_Final.pdf"
"C:\Users\Misaki\Downloads\Documents\Presentation\SIGGRAPH2022-Advances-Lumen-Wright et al.pdf"


| 方案 | 零 Mesh Card / 零烘焙 | 全光源（自发光 / 天空 / 平行 / 点聚光） | 反射（能否扔 Probe） | 透明 & 体积雾 | 实测耗时参考 | 最值得偷的核心思路 |
| :---- | :---- | :---- | :---- | :---- | :---- | :---- |
| **UE5 Lumen** (2021 Talk) | 本讲只覆盖 Final Gather，底层依赖 Surface Cache 供能 | 天空 / 自发光 / 多反弹（依赖底层缓存） | 粗糙高光白嫖 Screen Probes，光滑高光走独立 RT Reflection | 仅 Opaque；透明和雾另有系统（WSRC 可复用） | PS5 1080p→4K TSR：3.7 ms (1/2 rpp) / 2.1 ms (1/8 rpp) | Screen Probes \+ SIS \+ Probe 空间滤波 \+ 粗糙高光复用 \+ 全分辨率 Bent Normal \+ 命中速度抗拖影 |
| **idTech 8** (2025) | **完全无 Mesh Card**，0 磁盘空间，零烘焙 | 靠 Cascaded Light Grid 直接复用光栅端光照循环 | 仍保留 BC6H Reflection Probes \+ SSR（RT 反射约 2 ms 主机砍了） | **一套 Irradiance Volume 通吃** Froxel 雾 / 粒子 / 玻璃 | RTX 4080 4K：约 1.7 ms（串行）；PS5 1440p：约 1.55 ms（异步） | 128-bit VBuffer 命中 \+ 按 Shader 间接分发的空间哈希着色缓存 \+ Light Grid \+ Froxel SH 复用 \+ RGB9E5 |
| **Unity 6.7** (2026) | **完全无 Mesh Card**，动态几何零烘焙 | **最强光源解耦**：MIS 自发光 \+ 光锥 BDPT 点/聚光灯 | 明确放弃（仅兼容 SSR） | 无体积雾，透明 WIP | RTX 3080 Ti 1440p：1.034 ms（RT 仅 0.188 ms，不含 BVH 更新） | 5D 离散化 \+ 无冲突 2 级表 \+ Kensler permute() \+ 光锥双向采样 \+ RIS 避坑经验 |

在开始拼装之前，有两件必须先说透的事：  
**先避开一个命名陷阱**：idTech 8 的 **World Radiance Cache** 和 UE5 Lumen 的 **World Space Radiance Cache** 名字几乎一模一样，存的东西却完全不同——

* **idTech 8 的 World Radiance Cache** 是**表面出射辐射度缓存**（(pos, \[normal\]) \-\> exitant radiance），用来**代替 Lumen 的 Mesh Card / Surface Cache** 给射线命中点提供免着色查表。  
* **UE5 Lumen 的 World Space Radiance Cache** 是**远场方向探测缓存**（(pos, dir) \-\> incoming radiance \+ dist），用来稳住长距离、小亮窗等高频远场入射光。

另外是一个关于反射的现实妥协：**Diffuse GI、粗糙反射、透明和体积雾都可以彻底告别 Probe，但光滑/镜面反射（roughness 大约 \< 0.35–0.4）没有任何低频空间缓存能直接替代清晰度**。要真正把 Reflection Probe 扔进垃圾桶，你必须把“光滑反射射线命中屏幕外几何后查世界着色缓存（以及极光滑镜面走轻量级 Bindless 分析着色）”做进同一套系统里。

## **核心架构：零 Mesh Card 的统一 GI \+ Reflection 管线**

结合你现在的管线底座（DX12 SM 6.6 Bindless、Visibility Buffer、Render Graph 异步计算、Froxel 体积雾和 AVBOIT），这套混合方案可以拆成四层，每一层都直接复用已有资产，不需要 Unity 那种妥协出来的独立低分辨率贴图池和未共享几何池。

### **1\. 底层着色缓存（彻底干掉 Mesh Card）：idTech 8 闭环 \+ Unity 5D 离散化**

idTech 8 证明了只要有 Bindless \+ Inline RayQuery，HWRT 完全可以只当“可见性工具”用——不需要为动态/复杂资产维护 Mesh Card 展开和表面图集，而是走一套类似 Visibility Buffer 的延迟着色闭环：

* **只追踪可见性，输出紧凑命中包**：射线命中后仅写入 instanceID、primID、barycentrics、hitDistance（idTech 8 是 128-bit，你甚至可以按现有 VisBuf 的打包格式对齐）。  
* **数据结构升级为 5D（位置 \+ 量化法线）**：idTech 8 用的是纯 3D 位置哈希（25 cm³ \+ 2 的幂次 LOD），墙角和薄墙正反面容易串光；这里借鉴 Unity/SHARC，用 (floor(pos / cellSize), 4×4 八面体法线) 做 5D 离散化。至于索引结构，如果你的视野/反射距离受限于固定范围（比如 8 级以相机为中心的 clipmap），Unity 的 **2 级表（平坦 u32 Lookup Buffer \+ 环形 Patch Buffer \+ 分摊整理）** 做到绝对 O(1) 且无哈希碰撞循环；但如果要兜底远距离反射射线命中任意位置，还是 **idTech 8 / Gautron 的 1D 空间哈希（带 checksum 与短窗口线性探测，支持按距离 LOD）** 更省显存且无边界限制。推荐优先选 **5D 空间哈希**，格式严格用 **RGB9E5**（别用 R11G11B10F，idTech 8 专门对比过它有偏绿/黄和无法表示纯白的色带问题；只有在老硬件不支持 RGB9E5 UAV 时退回 RGBA16F）。  
* **按 Shader 类型间接分发着色**：命中并需要更新/新分配的 cell 用原子计数压入按 shader 原型分类的 active list（通常不到 10 个原型：标准不透明、自发光、植被等），在 Async Compute 上 Indirect Dispatch。直接复用你现有的 Bindless 顶点/索引/材质纹理和光栅端同一套光照函数，每帧大约只更新 20k–32k 个 active cell 并跨帧复用。  
* **去调度偏置**：如果从屏幕空间像素竞态写入 cell 的采样原点，GPU 往往先调度顶部 thread group，会造成采样偏置；在写入 pass 上加上 Unity 用的 **Kensler permute()** 随机打乱像素坐标即可解决（在 1/4 分辨率上跑，缓存损失几乎可以忽略）。

### **2\. 统一光源采样（一套缓存更新通吃全部光源）**

把 **idTech 8 的 Cascaded Light Grid** 当世界空间光源查询底座，再把 **Unity 的光源解耦策略** 塞进上面那 \~20k 个 Surface Cache cell 的着色循环里：

* **世界空间光源网格（解决屏幕外着色）**：照搬 idTech 8 的 Cascaded Light Grid（16×16×16 × 8 级指数分布，首级 32 m，\~30 MB，1 次 Async Compute 用 coarse-to-detailed \+ groupshared flat bit array，PC 端约 0.1 ms）。这样无论是相机背后、遮挡后还是反射射线打到的 cache cell，都能查到附近的全部 punctual/area lights。  
* **Sky \+ Directional Light**：每个更新的 cell 打 1 条显式太阳阴影射线（Inline RayQuery），环境半球射线 miss 时直接读天空/大气贴图。  
* **Emissive Triangles（无 Mesh Card 也能稳住小自发光体）**：维护一份 GPU 自发光三角形列表，采用 Unity 的 **显式采样 \+ 半球采样 MIS（Veach 1997）**，彻底解决极小自发光几何体爆噪点的问题。如果场景里自发光三角形上千，再把显式挑选器升级成 **ReGIR**（基于世界空间网格的 Reservoir）。  
* **Punctual Lights / Spot / Area Lights**：常规直接照明直接走 Cascaded Light Grid（如果你现有光照评估支持矩形/管状面光，这里同样按光源列表抽样+解析立体角/LTC 即可）。对于**照亮面积极小的强聚光灯/近墙点光产生的间接反弹**，引入 Unity 的 **Light Cone Sampling（单步 BDPT）**：先加一个极轻量的 Light Ray Dispatch，从高贡献聚光/点光（乃至面光的出射半球）射出一小批 light rays 记录命中点；然后缓存 cell 着色时用 streaming RIS 选一条好 light ray，再用 **1 条 reconnection ray** 校验可见性并乘上雅可比项 ${G}_{1}{G}_{2}^{-1}$。  
* **多反弹（Multi-Bounce）**：着色 cache cell 时直接查**上一帧的 Cascaded Irradiance Volume**（idTech 8 路线），零额外追踪就能得到极其稳定的近似无限反弹。需要更精确的局部反弹时，可以在命中未缓存区域时允许触发新 cell 分配（类似 Unity 带 rank 上限的 Bounce Allocation），防止在闭合暗室内漏能。  
* **踩坑提醒（来自 Unity）**：**不要**在粗粒度 world cache cell 上硬套 ReSTIR GI，邻域好候选太少、目标函数太糊反而会因为重采样引入额外方差（Talbot 2005）；把 RIS/ReGIR 留给**光源挑选**这种候选数多、目标函数锐利的环节。

### **3\. Opaque Final Gather 与彻底扔掉 Reflection Probe**

前面做完后，你的 5D Surface Cache 已经存好了包含“全光源 \+ 多反弹”的世界空间出射辐射度。消费端只需要做到**尽量零着色查表**。  
**Diffuse GI 前端（选 Lumen 思路，换 idTech 8 后端）：**

* 如果追求极致速度和极简代码，idTech 8 的 1/2 res、1 rpp 蓝噪声余弦采样 \+ 2-band SH \+ 可分离双边高斯 \+ 4-tap 泊松上采样已经能压到 PC 4K \~1.7 ms。  
* 但既然你的目标是 **High Quality \+ 顺手解决反射**，更推荐采用 **UE5 Lumen 的 Screen Probe Radiance Cache（\~1/16 res、8×8 八面体、16→8→4 自适应细分 \+ flood fill）** 作为 Final Gather 前端，**但把它的命中着色替换成 idTech 8 的三级零着色查表**（1. 上帧屏幕颜色（在视锥且未遮挡） → 2\. 5D Surface Radiance Cache → 3\. Cascaded Irradiance Volume 兜底）。  
* 同样借走 Lumen 最划算的 4 个技巧：**Structured Importance Sampling（SIS）**（用上帧 Screen Probe 入射光 × 当前 GBuffer/VisBuf BRDF 在八面体 quadtree 上重分配射线，**只允许用 BRDF PDF 剔除、绝不用近似的光照 PDF 剔除**）、**3×3 Probe 空间滤波**（等价 \~48×48 屏幕核，重投影前 clamp 邻居 hit distance 保住接触阴影）、**3 阶 SH 漫反射积分**（避免高频 BRDF 采样噪声和 mip 自发光）、以及**追踪命中速度（hit velocity）** 在动态物体掠过时切到快速更新模式（降时间滤波、升空间滤波）。  
* 再补一个全分辨率 **Screen-Space Bent Normal / Directional Occlusion**（Lumen 和 idTech 8 都上了这一步，追踪距离挂钩探针间距约 16 px），把降分辨率丢失的接触阴影、POM 微细节和镜面遮蔽（specular occlusion）补回来。

**Specular Reflections（真正淘汰 Reflection Probe 的三档分层）：**

* **粗糙反射（roughness 大约 \> 0.4–0.5）**：GGX 重要性采样方向，**直接查 Screen Probes 的八面体辐射度**（miss 或 disocclusion 退到 Cascaded/Surface Cache），零额外射线，直接白嫖前面所有的 SIS 和滤波。  
* **中低粗糙度反射（roughness 大约 0.08–0.45）**：先走 HZB/SSR 屏幕空间追踪（保住屏内锐利度且便宜），未命中时发射 **1/2 分辨率 1 rpp HWRT RayQuery**，命中点同样执行**三级零着色查表（Screen → 5D Surface Cache → Irradiance Volume）**，再接一个带 hit-distance 权重的 Specular 时空降噪器（类似 ReBLUR/SVGF 思路）。命中后不跑完整着色循环，正是破除 idTech 8 反射 \~2 ms 瓶颈的关键。  
* **极光滑镜面/镀铬/水洼（roughness 大约 \< 0.08）**：25 cm 的 surface cache patch 在清晰镜面里会明显发糊出块；对于这一小撮像素，在屏幕外 HWRT 命中时改跑一个**极轻量的 Bindless 分析光着色**（读贴图 albedo × \[太阳阴影射线 \+ Light Grid 主光源 \+ Cascaded Irradiance Volume\]），并优先把命中位置塞进下一帧 cache 更新。这样既没有首帧黑闪和块状马赛克，也完全不需要手摆任何一张 BC6H Reflection Probe。

### **4\. Volumetric Voxel Fog 与 Transparent / AVBOIT（零额外射线统一）**

这部分直接抄 **idTech 8 的标准答案**，成本低到几乎可以忽略：

* 每帧用 1 次 Compute Dispatch（\~0.08 ms）把 **5D Surface Cache** 的结果和可见性汇总进 **Cascaded Irradiance Volume**（16×16×16 × 6 级 \+ 局部卷，交错更新：每帧 1 级 cascade \+ 1 局部卷，存 RGB9E5 \+ RG16F Chebyshev 可见性，防止薄墙漏光）。  
* **Froxel 体积雾**：直接在你现有的 froxel 光散射 Pass（已支持面光/管光）里多读 1 次 **Cascaded Irradiance Volume** 的 2-band SH，顺便按相位函数做一点各向异性散射，雾气就同时吃到了天空、平行光、自发光、点/聚光灯的间接反弹。  
* **Transparent / 粒子 / AVBOIT**：借用 idTech 8 的 **Froxels Irradiance Volume**（在雾的散射 dispatch 里顺手把当前 froxel 的 2-band SH 存下来，约 25–50 MB），所有透明层和粒子直接按视空间坐标 1 次采样搞定 diffuse GI，完全不用再各走一遍 probe 查表（如果你对薄墙附近精度要求更高，也可以让透明物直接采样 Cascaded Irradiance Volume）。对于光滑玻璃/透明液体，漫反射走 Froxel SH，高光反射直接接进上面的 Smooth/Rough 反射分支（低粗糙度层发射额外反射射线或查 5D Surface Cache）。

## **Frame Graph 排布与耗时估算**

下面给出一个针对 **RTX 4070 Ti 级别、\~1440p 内部渲染分辨率** 的理论排布和粗略预算（参考点：idTech 8 在 RTX 4080 4K 串行约 1.7 ms；Unity 在 RTX 3080 Ti 1440p 总计 1.034 ms；Lumen PS5 1080p→4K 3.7 ms；以下估算**不含 TLAS/BLAS 构建与更新**，若是原生 4K 不开超分，屏幕空间 Pass 会明显上涨）：

| 阶段 / Pass | 分辨率 / 工作量 | Async Compute | 估算耗时 | 主要参考来源 |
| :---- | :---- | :---- | :---- | :---- |
| 1\. Cascaded Light Grid | 16³ × 8 级，OBB vs AABB | 是 | \~0.10 ms | idTech 8 |
| 2\. World Visibility Sampling | 交错 1 级 IV cascade（16³，32–64 射线） | 是 | \~0.10–0.20 ms | idTech 8 |
| 3\. Light Ray Dispatch（按需） | 仅强聚光/小点光/关键面光光锥 | 是 | \~0.05–0.15 ms | Unity 6.7 |
| 4\. 5D Surface Cache Update | \~20k–32k active cell，按 shader indirect，含 MIS/ReGIR \+ BDPT 重连 | 是 | \~0.25–0.50 ms | idTech 8 \+ Unity 6.7 |
| 5\. Cascaded Irradiance Volume Update | 8×8 八面体 tile，仅读 Surface Cache | 是 | \~0.07–0.10 ms | idTech 8 |
| 6\. Opaque Final Gather \+ 滤波 \+ SH3 积分 | \~1/16 Screen Probes（或 1/2 res 1 rpp） | 否 | \~0.60–1.20 ms | UE5 Lumen / idTech 8 |
| 7\. Screen-Space Bent Normal / DO | 全分辨率 \~16 px 短距 march | 否 | \~0.20–0.40 ms | UE5 Lumen \+ idTech 8 |
| 8\. Specular Reflections（无 Probe） | 粗糙读 Probe；光滑 SSR \+ 1/2 res HWRT 查缓存 \+ 镜面轻量着色 \+ 降噪 | 否（追踪可异步重叠） | \~0.50–1.50 ms | UE5 Lumen \+ idTech 8 |
| 9\. Froxel GI 注入 & 导出 Froxel SH | 寄生在现有体积雾光散射 Pass | 可选 | \~0.05–0.10 ms | idTech 8 |
| **合计（估算）** | **\~1440p 内部渲染分辨率** | 串行 / 异步重叠 | **\~2.0–4.2 ms / \~1.5–3.2 ms** |  |

*(注：因为 1–5 阶段全是纯计算/RayQuery 且几乎不碰当帧 GBuffer，能极其干净地塞进你 Render Graph 的 Async Compute 队列里和主阴影/光栅 GBuffer 阶段并行藏掉大半开销。)*

## **落地顺序与最容易踩的坑**

如果你打算自己动手搭，强烈建议拆成三个阶段推进，避免一上来同时调四套降噪和两套缓存：

> 1. **阶段 1（跑通闭环，先挂个实验开关）**：Cascaded Light Grid \+ 5D Surface Radiance Cache（RGB9E5，先接平行光 \+ 天空 \+ 点光列表）+ Cascaded Irradiance Volume \+ **先用 idTech 8 的 1/2 res 1 rpp Final Gather**（写起来比 Screen Probe 简单太多）+ Froxel SH 注入给体积雾和 AVBOIT 透明物。到这一步整个渲染管线就彻底告别静态烘焙和 Mesh Card 了。  
> 2. **阶段 2（补齐所有光源）**：加 GPU 自发光三角形列表 \+ MIS（后期三角形多了再上 ReGIR）和聚光灯/面光的 Light Cone BDPT light ray dispatch。  
> 3. **阶段 3（拔高画质 \+ 彻底干掉 Reflection Probe）**：把 Final Gather 升级成 Lumen 的 Screen Probes \+ SIS \+ Hit Velocity 抗拖影 \+ 全分辨率 Bent Normal；同时接通“粗糙高光查 Screen Probes \+ 光滑高光 SSR/HWRT 查 Surface Cache \+ 极光滑镜面轻量分析着色”的三档反射。

最后提三个这三个方案里**最容易翻车的工程细节**：

* **防止直接光与自发光双重计数**：Final Gather 和 Specular 射线命中自发光三角形时，只有与显式采样做过正确 MIS 权重的路径才应该加上 Le；而且主表面自身的直接照明绝不能再从缓存里漏一次自发光（所以 Lumen 的世界探针需要跳过插值足迹，idTech 8 的屏幕射线需要做偏移和自相交过滤）。  
* **动态物体与薄墙穿透（Patch inside geometry）**：Unity 明确指出移动物体会导致 cell 落入几何体内产生黑斑或漏光；除了 5D 法线量化和射线起点沿法线做 bias，记得给 Surface Cache 加上“未命中/无效帧计数器”，及时淘汰被新移过来的墙遮住或塞进体内的死 cell。  
* **高分辨率与噪点/延迟权衡**：Screen Probe 位置抖动、Surface Cache 跨帧复用以及随机光锥采样都逃不掉经典的“噪点 vs 拖影（noise/lag）”权衡；实测时最好先用大场景（比如带大量自发光和深室内反弹的 Sponza 类场景）把 **Hit Velocity 快速模式** 和 **RGB9E5 钳制/防火花（firefly clamp）** 调稳，再谈反射锐度。
