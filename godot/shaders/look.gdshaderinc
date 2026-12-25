// What a look does to a surface. Shared by 3D models and images in a scene.
// Smoother than this, the sun's reflection is a blinding dot, which looks like a fault.
const float SMOOTHEST = 0.14;

uniform sampler3D table : filter_linear, repeat_disable;
uniform float table_size = 0.0; // 0 without a color correction
uniform vec3 paint : source_color = vec3(1.0);
uniform float cover = 0.0;
uniform float gloss = 0.0;
uniform float metal = 0.0;
uniform float varnish = 0.0;
uniform float glow = 0.0;

vec3 to_srgb(vec3 c) {
	return mix(1.055 * pow(max(c, vec3(0.0)), vec3(1.0 / 2.4)) - 0.055, c * 12.92, lessThan(c, vec3(0.0031308)));
}

vec3 to_linear(vec3 c) {
	return mix(pow((c + 0.055) / 1.055, vec3(2.4)), c / 12.92, lessThan(c, vec3(0.04045)));
}

vec3 color_of(vec3 own) {
	vec3 color = mix(own, paint, cover);
	if (table_size > 0.0) {
		vec3 place = clamp(to_srgb(color), 0.0, 1.0) * (table_size - 1.0) / table_size + 0.5 / table_size;
		color = to_linear(clamp(textureLod(table, place, 0.0).rgb, 0.0, 1.0));
	}
	return color;
}
