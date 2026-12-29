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
#ifdef EXTRAS
// For models from USD files: light of their own, holes, and glass.
uniform sampler2D shine : source_color, filter_linear_mipmap_anisotropic, hint_default_white;
uniform vec3 shine_color = vec3(0.0);
uniform bool ends = false; // its images don't begin again beyond their rims
uniform float cut = 0.0; // what is less opaque is a hole; at 0 it is glass
uniform float moment = 0.0; // another number for each of the pictures that are averaged

// A pattern of dots without clumps.
float dots(vec2 place) {
	return fract(52.9829189 * fract(dot(place, vec2(0.06711056, 0.00583715))));
}
#endif

void fragment() {
	vec2 place = UV;
#ifdef EXTRAS
	place = ends ? clamp(UV, 0.0, 1.0) : UV;
#endif
	vec3 own = texture(colors, place).rgb * tint.rgb;
	if (vertex_colors) {
		own *= COLOR.rgb;
	}
#ifdef EXTRAS
	// Glass lets as many of the averaged pictures through as it should. That needs no order, and its shadow is right too.
	float opaque = texture(colors, place).a * tint.a;
	if (opaque < (cut > 0.0 ? cut : shows > 0 ? 0.5 : max(0.001, fract(dots(FRAGCOORD.xy) + moment * 0.61803399)))) {
		discard;
	}
#endif
	vec4 made = texture(surface, place);
	ALBEDO = color_of(own);
	ROUGHNESS = clamp(made.g * roughness - gloss, SMOOTHEST, 1.0);
	METALLIC = clamp(made.b * metallic + metal, 0.0, 1.0);
	// Generated meshes have points where normals cancel out; such a pixel would spread over the picture.
	if (!(dot(NORMAL, NORMAL) > 0.0001)) {
		NORMAL = VIEW;
	}
#ifdef BUMPS
	NORMAL_MAP = texture(bumps, place).rgb;
	NORMAL_MAP_DEPTH = bump_depth;
#endif
	CLEARCOAT = varnish;
	CLEARCOAT_ROUGHNESS = SMOOTHEST;
	EMISSION = ALBEDO * glow * own_light;
#ifdef EXTRAS
	EMISSION += texture(shine, place).rgb * shine_color * own_light;
#endif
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
