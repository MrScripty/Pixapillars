// What a surface is instead of how it looks, for render passes. The numbers go out as light, which the engine leaves alone
// when nothing shines and nothing is corrected.
uniform int shows = 0; // 0 how it looks, 1 its color, 2 which way it faces, 3 how far it is, 4 its number
uniform float mark = 0.0;
uniform float furthest = 1.0;

// For pictures of single lights: whether what shines by itself does.
uniform float own_light = 1.0;

vec3 data_of(vec3 color, vec3 normal, vec3 vertex, mat4 from_view) {
	if (shows == 1) {
		return color;
	}
	if (shows == 2) {
		// Z points up, as in Blender and in the numbers the app shows.
		vec3 way = normalize((from_view * vec4(normal, 0.0)).xyz);
		return vec3(way.x, -way.z, way.y) * 0.5 + 0.5;
	}
	if (shows == 3) {
		// One number of the picture is too coarse for it, but whole numbers up to 1024 are exact.
		float far = clamp(-vertex.z / furthest, 0.0, 1.0) * 1024.0;
		float middle = fract(far) * 1024.0;
		return vec3(floor(far), floor(middle), fract(middle) * 1024.0);
	}
	return vec3(mark, 0.0, 0.0);
}
