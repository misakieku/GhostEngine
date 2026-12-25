#ifndef GHOST_TEMPLATE_VSMSHADOW
#define GHOST_TEMPLATE_VSMSHADOW

#if defined(GHOST_TEMPLATE_LIT)
#include "Lit/Lit_Common.template.hlsl"
#elif defined(GHOST_TEMPLATE_UNLIT)
#include "Unlit/Unlit_Common.template.hlsl"
#else
#error "Unsupported template type for VSM shadow."
#endif

#ifndef VSM_SHADOW_PIXEL_STAGE
#define VSM_SHADOW_PIXEL_STAGE 1
#endif
#include "EngineResources/Shaders/Lighting/VsmRaster.hlsl"

#endif // GHOST_TEMPLATE_VSMSHADOW
