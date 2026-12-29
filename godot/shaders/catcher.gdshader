shader_type spatial;
render_mode ambient_light_disabled, specular_disabled;

#include "data.gdshaderinc"

// The floor in front of a picture as the backdrop: the same picture, darkened by the shadows of the main light.
// It isn't transparent, because then its soft shadows wouldn't be smoothed over several frames.
uniform sampler2D picture : source_color, filter_linear_mipmap, repeat_disable;
uniform vec2 fit = vec2(1.0); // the part of the picture that fills the frame
uniform bool has_sun = true;
uniform bool is_around = false; // the picture is a panorama
uniform float turn = 0.0;
const float DEEPEST = 0.75;

void fragment() {
	vec2 place = (SCREEN_UV - 0.5) * fit + 0.5;
	if (is_around) {
		// Where the sky would be seen through the floor. The engine finds the place in a panorama in the same way.
		vec3 way = normalize((INV_VIEW_MATRIX * vec4(-VIEW, 0.0)).xyz);
		float around = atan(way.x, -way.z) + turn;
		place = vec2(fract(around / TAU), acos(clamp(way.y, -1.0, 1.0)) / PI);
	}
	vec3 behind = is_around ? textureLod(picture, place, 0.0).rgb : texture(picture, place).rgb;
	ALBEDO = has_sun ? behind : vec3(0.0);
	EMISSION = has_sun ? vec3(0.0) : behind * own_light;
	if (shows > 0) {
		// Its color is only that of the picture behind it.
		EMISSION = data_of(vec3(0.0), NORMAL, VERTEX, INV_VIEW_MATRIX);
		ALBEDO = vec3(0.0);
	}
}

void light() {
	if (LIGHT_IS_DIRECTIONAL) {
		// It shows a picture and isn't lit, so it belongs to what shines by itself.
		DIFFUSE_LIGHT += vec3(1.0 - (1.0 - ATTENUATION) * DEEPEST) * own_light;
	}
}
