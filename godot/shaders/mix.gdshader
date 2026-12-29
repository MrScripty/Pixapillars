shader_type spatial;
render_mode unshaded, cull_disabled, depth_test_disabled, depth_draw_never, shadows_disabled, ambient_light_disabled, fog_disabled;

// The pictures of the lights added up again, each with its own strength and color. It fills the view, whatever the camera does.
uniform sampler2DArray lights : filter_linear, repeat_disable;
uniform vec3 factors[700];
uniform int count = 0;

// Or a finished sum, which has all pixels.
uniform sampler2D whole : filter_nearest, repeat_disable;
uniform bool is_whole = false;

void vertex() {
	POSITION = vec4(VERTEX.xy, 1.0, 1.0);
	UV = vec2(UV.x, 1.0 - UV.y);
}

void fragment() {
	vec3 light = vec3(0.0);
	if (is_whole) {
		light = textureLod(whole, UV, 0.0).rgb;
	} else {
		for (int index = 0; index < count; index++) {
			light += textureLod(lights, vec3(UV, float(index)), 0.0).rgb * factors[index];
		}
	}
	ALBEDO = light;
}
