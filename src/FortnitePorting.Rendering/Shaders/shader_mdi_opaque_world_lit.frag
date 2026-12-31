#version 460 core
#extension GL_ARB_bindless_texture : require
layout(early_fragment_tests) in;
#define MDI_OPAQUE_WORLD_LIT
#include "common_mdi_opaque_frag.glsl"
