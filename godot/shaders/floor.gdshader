shader_type spatial;

#include "data.gdshaderinc"

// A floor without an edge: far away it becomes the backdrop.
uniform vec3 color : source_color = vec3(0.6);
uniform vec3 backdrop : source_color = vec3(0.5);
uniform float shine = 0.1;
uniform float reach = 10.0;
uniform float still_floor = 0.5; // for passes: where it is more backdrop than this, it is none
varying vec3 place;

void vertex() {
	place = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
	float far = smoothstep(reach * 0.12, reach * 0.9, length(place.xz - MODEL_MATRIX[3].xz));
	ALBEDO = color * (1.0 - far);
	ROUGHNESS = mix(0.95, 0.06, sqrt(shine));
	SPECULAR = 0.5 * (1.0 - far);
	EMISSION = backdrop * far * own_light;
	AO_LIGHT_AFFECT = 1.0 - far;
	if (shows > 0) {
		// Another limit in each pixel, so that no steps show in the average. Distances aren't averaged.
		float noise = fract(52.9829189 * fract(dot(floor(FRAGCOORD.xy), vec2(0.06711056, 0.00583715))));
		if (far > (shows == 3 ? 0.5 : fract(still_floor + noise))) {
			discard;
		}
		EMISSION = data_of(color, NORMAL, VERTEX, INV_VIEW_MATRIX);
		ALBEDO = vec3(0.0);
		SPECULAR = 0.0;
	}
}
