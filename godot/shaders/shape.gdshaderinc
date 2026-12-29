// The surface of a 3D model, as its file describes it and a look changes it.
#include "look.gdshaderinc"
#include "data.gdshaderinc"

uniform sampler2D colors : source_color, filter_linear_mipmap_anisotropic, hint_default_white;
uniform vec4 tint : source_color = vec4(1.0);
uniform sampler2D surface : filter_linear_mipmap_anisotropic, hint_default_white; // roughness in green, metal in blue
uniform float roughness = 1.0;
uniform float metallic = 0.0;
#ifdef BUMPS
uniform sampler2D bumps : hint_normal, filter_linear_mipmap_anisotropic;
uniform float bump_depth = 1.0;
#endif
uniform bool vertex_colors = false;

void fragment() {
	vec3 own = texture(colors, UV).rgb * tint.rgb;
	if (vertex_colors) {
		own *= COLOR.rgb;
	}
	vec4 made = texture(surface, UV);
	ALBEDO = color_of(own);
	ROUGHNESS = clamp(made.g * roughness - gloss, SMOOTHEST, 1.0);
	METALLIC = clamp(made.b * metallic + metal, 0.0, 1.0);
	// Generated meshes have points where normals cancel out; such a pixel would spread over the picture.
	if (!(dot(NORMAL, NORMAL) > 0.0001)) {
		NORMAL = VIEW;
	}
#ifdef BUMPS
	NORMAL_MAP = texture(bumps, UV).rgb;
	NORMAL_MAP_DEPTH = bump_depth;
#endif
	CLEARCOAT = varnish;
	CLEARCOAT_ROUGHNESS = SMOOTHEST;
	EMISSION = ALBEDO * glow * own_light;
	SPECULAR = 0.5;
	if (shows > 0) {
		vec3 facing = NORMAL;
#ifdef BUMPS
		// As the engine does it afterwards.
		vec2 bump = NORMAL_MAP.xy * 2.0 - 1.0;
		facing = normalize(mix(NORMAL, TANGENT * bump.x + BINORMAL * bump.y + NORMAL * sqrt(max(0.0, 1.0 - dot(bump, bump))), bump_depth));
#endif
		EMISSION = data_of(ALBEDO, facing, VERTEX, INV_VIEW_MATRIX);
		ALBEDO = vec3(0.0);
		SPECULAR = METALLIC = CLEARCOAT = 0.0;
	}
}
