shader_type spatial;
render_mode cull_disabled, alpha_to_coverage;

#include "look.gdshaderinc"
#include "data.gdshaderinc"

// An image standing in a scene, without what is transparent in it and with its background cut away if asked.
// What shows here is what can be clicked, so Mask.Shows has to follow.
uniform sampler2D colors : source_color, filter_linear_mipmap_anisotropic, repeat_disable;
uniform sampler2D outline : filter_linear, repeat_disable, hint_default_white;
uniform bool unlit = false;
uniform bool brushed = false; // its mask is being painted, so it is shown as it is
uniform bool shows_cut = false;

void fragment() {
	vec4 pixel = texture(colors, UV);
	vec3 color = color_of(pixel.rgb);
	ALBEDO = unlit ? vec3(0.0) : color;
	SPECULAR = unlit ? 0.0 : 0.5;
	ROUGHNESS = clamp(0.85 - gloss, SMOOTHEST, 1.0);
	METALLIC = unlit ? 0.0 : clamp(metal, 0.0, 1.0);
	CLEARCOAT = unlit ? 0.0 : varnish;
	CLEARCOAT_ROUGHNESS = SMOOTHEST;
	EMISSION = color * (glow + (unlit ? 1.0 : 0.0)) * own_light;
	float stays = texture(outline, UV).r;
	if (brushed) {
		// The step is where the image ends otherwise.
		vec3 cut = pixel.rgb * 0.16 + vec3(0.2, 0.006, 0.012);
		ALBEDO = vec3(0.0);
		SPECULAR = METALLIC = CLEARCOAT = 0.0;
		EMISSION = shows_cut ? mix(cut, pixel.rgb, smoothstep(0.55, 0.65, stays)) : pixel.rgb;
		stays = shows_cut ? 1.0 : stays;
	}
	ALPHA = min(pixel.a, stays);
	ALPHA_SCISSOR_THRESHOLD = 0.6;
	ALPHA_ANTIALIASING_EDGE = 0.3;
	ALPHA_TEXTURE_COORDINATE = UV * vec2(textureSize(colors, 0));
	if (shows > 0) {
		if (ALPHA < ALPHA_SCISSOR_THRESHOLD) {
			discard;
		}
		ALPHA = 1.0;
		EMISSION = data_of(color, NORMAL, VERTEX, INV_VIEW_MATRIX);
		ALBEDO = vec3(0.0);
		SPECULAR = METALLIC = CLEARCOAT = 0.0;
	}
}
