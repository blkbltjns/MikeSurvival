shader_type spatial;
render_mode cull_disabled, depth_draw_opaque;

#define IS_FAR_RING
#include "res://Shaders/conifer_impostor_common.gdshaderinc"
