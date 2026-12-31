#version 460 core
layout(early_fragment_tests) in;
#define SCATTER_DEPTH_PREPASSED
#include "common_scatter_frag.glsl"
