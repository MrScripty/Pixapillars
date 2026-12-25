shader_type canvas_item;
render_mode blend_disabled;

// The finished picture: the scene's linear light becomes sRGB and goes through the color correction.
uniform sampler3D table : filter_linear, repeat_disable;
uniform float table_size = 0.0;

void fragment() {
	vec3 c = clamp(texture(TEXTURE, UV).rgb, 0.0, 1.0);
	c = mix(1.055 * pow(c, vec3(1.0 / 2.4)) - 0.055, c * 12.92, lessThan(c, vec3(0.0031308)));
	if (table_size > 0.0) {
		c = clamp(textureLod(table, c * (table_size - 1.0) / table_size + 0.5 / table_size, 0.0).rgb, 0.0, 1.0);
	}
	// Less than one step of 8 bits, so that smooth gradients show no bands.
	float noise = fract(52.9829189 * fract(dot(floor(FRAGCOORD.xy), vec2(0.06711056, 0.00583715)))) - 0.5;
	COLOR = vec4(c + noise / 255.0, 1.0);
}
