shader_type spatial;

// A floor without an edge: far away it becomes the backdrop.
uniform vec3 color : source_color = vec3(0.6);
uniform vec3 backdrop : source_color = vec3(0.5);
uniform float shine = 0.1;
uniform float reach = 10.0;
varying vec3 place;

void vertex() {
	place = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
	float far = smoothstep(reach * 0.12, reach * 0.9, length(place.xz - MODEL_MATRIX[3].xz));
	ALBEDO = color * (1.0 - far);
	ROUGHNESS = mix(0.95, 0.06, sqrt(shine));
	SPECULAR = 0.5 * (1.0 - far);
	EMISSION = backdrop * far;
	AO_LIGHT_AFFECT = 1.0 - far;
}
