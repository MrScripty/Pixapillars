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

// Up to the middle of the last pixel, since beyond that the opposite rim is mixed in.
vec2 within(vec2 place, ivec2 size) {
	vec2 rim = 0.5 / vec2(size);
	return ends ? clamp(place, rim, 1.0 - rim) : place;
}
#define AT(image) within(UV, textureSize(image, 0))

// A pattern of dots without clumps.
float dots(vec2 place) {
	return fract(52.9829189 * fract(dot(place, vec2(0.06711056, 0.00583715))));
}
#else
#define AT(image) UV
#endif

#ifdef NETWORK
uniform bool is_loose = false; // it doesn't know how images lie on it
uniform mat4 net_home = mat4(1.0); // to the middle of the object's foot, with its longest edge as 1
varying vec3 net_point;
varying vec3 net_normal;
#ifdef FILE_HOME
varying vec3 file_point;
varying vec3 file_normal;
#endif
#ifdef BAKE
// For files: the surface is laid out flat, as its images are, or seen aslant when only its mean counts.
uniform bool is_aslant = false;
varying vec3 bake_normal;
#endif

void vertex() {
	net_point = (net_home * vec4(VERTEX, 1.0)).xyz;
	net_normal = transpose(inverse(mat3(net_home))) * NORMAL;
#ifdef FILE_HOME
	file_point = CUSTOM0.xyz;
	file_normal = CUSTOM1.xyz;
#endif
#ifdef BAKE
	bake_normal = MODEL_NORMAL_MATRIX * NORMAL;
	vec2 at = is_aslant ? vec2(0.5 + 0.6 * net_point.x + 0.35 * net_point.z, 0.2 + 0.6 * net_point.y + 0.3 * net_point.z) : UV;
	POSITION = vec4(at * 2.0 - 1.0, 0.5, 1.0);
#endif
}
#endif

void fragment() {
	vec3 own = texture(colors, AT(colors)).rgb * tint.rgb;
	if (vertex_colors) {
		own *= COLOR.rgb;
	}
#ifdef EXTRAS
	// Glass lets as many of the averaged pictures through as it should. That needs no order, and its shadow is right too.
#ifdef SOLID
	// Its file says that nothing shines through, whatever its images have there.
	float opaque = 1.0;
#else
	float opaque = texture(colors, AT(colors)).a * tint.a;
#endif
#endif
	vec4 made = texture(surface, AT(surface));
	// Generated meshes have points where normals cancel out; such a pixel would spread over the picture.
	if (!(dot(NORMAL, NORMAL) > 0.0001)) {
		NORMAL = VIEW;
	}
#ifdef BAKE
	// Which side is in front says nothing here, but the engine has turned the normal by it.
	NORMAL = normalize(mat3(VIEW_MATRIX) * bake_normal);
	vec3 along = dFdx(VERTEX) * sign(dFdx(UV.x));
	along = normalize(along - NORMAL * dot(along, NORMAL));
	vec3 upward = -dFdy(VERTEX) * sign(dFdy(UV.y));
	upward = normalize(upward - NORMAL * dot(upward, NORMAL));
	TANGENT = along;
	BINORMAL = upward;
#elif defined(NETWORK)
	// The engine has something of its own there when the file doesn't say it.
	vec2 right = dFdx(UV);
	vec2 down = dFdy(UV);
	float turn = right.x * down.y - down.x * right.y;
	if (is_loose && turn != 0.0) {
		vec3 along = (dFdx(VERTEX) * down.y - dFdy(VERTEX) * right.y) * sign(turn);
		vec3 upward = (dFdx(VERTEX) * down.x - dFdy(VERTEX) * right.x) * sign(turn);
		along -= NORMAL * dot(along, NORMAL);
		upward -= NORMAL * dot(upward, NORMAL);
		if (dot(along, along) > 0.0 && dot(upward, upward) > 0.0) {
			TANGENT = normalize(along);
			BINORMAL = normalize(upward);
		}
	}
#endif
#ifdef NETWORK
	Spot spot;
	spot.uv = vec2(UV.x, 1.0 - UV.y);
	spot.point = net_point;
	spot.world = (INV_VIEW_MATRIX * vec4(VERTEX, 1.0)).xyz;
	spot.normal = normalize(mat3(INV_VIEW_MATRIX) * NORMAL);
	spot.own_normal = normalize(net_normal);
#ifdef FILE_HOME
	spot.file_point = file_point;
	spot.file_normal = normalize(file_normal);
#endif
	spot.tangent = mat3(INV_VIEW_MATRIX) * TANGENT;
	spot.bitangent = mat3(INV_VIEW_MATRIX) * BINORMAL;
	spot.view = mat3(INV_VIEW_MATRIX) * VIEW;
	spot.color = COLOR.rgb;
	Made net;
	net.color = own;
	net.metal = clamp(made.b * metallic, 0.0, 1.0);
	net.roughness = clamp(made.g * roughness, 0.0, 1.0);
	net.shine = 0.5;
	net.brushed = net.brush_turn = net.coat = net.coat_roughness = 0.0;
	net.glow = vec3(0.0);
	net.opacity = 1.0;
	net.normal = spot.normal;
#ifdef BUMPS
	// As the engine does it.
	vec2 dent = texture(bumps, AT(bumps)).rg * 2.0 - 1.0;
	net.normal = normalize(mix(spot.normal, spot.tangent * dent.x + spot.bitangent * dent.y + spot.normal * sqrt(max(0.0, 1.0 - dot(dent, dent))), bump_depth));
#endif
#ifdef EXTRAS
	net.glow = texture(shine, AT(shine)).rgb * shine_color;
	net.opacity = opaque;
#endif
	net = network(spot, net);
	own = net.color;
#ifdef EXTRAS
	opaque = net.opacity;
#endif
#endif
#if defined(EXTRAS) && !defined(BAKE)
	if (opaque < (cut > 0.0 ? cut : shows > 0 ? 0.5 : max(0.001, fract(dots(FRAGCOORD.xy) + moment * 0.61803399)))) {
		discard;
	}
#endif
	ALBEDO = color_of(own);
	ROUGHNESS = clamp(made.g * roughness - gloss, SMOOTHEST, 1.0);
	METALLIC = clamp(made.b * metallic + metal, 0.0, 1.0);
#ifdef NETWORK
	ROUGHNESS = clamp(net.roughness - gloss, SMOOTHEST, 1.0);
	METALLIC = clamp(net.metal + metal, 0.0, 1.0);
	NORMAL = normalize(mat3(VIEW_MATRIX) * net.normal);
#elif defined(BUMPS)
	NORMAL_MAP = texture(bumps, AT(bumps)).rgb;
	NORMAL_MAP_DEPTH = bump_depth;
#endif
	CLEARCOAT = varnish;
	CLEARCOAT_ROUGHNESS = SMOOTHEST;
#ifdef NETWORK
	CLEARCOAT = max(varnish, net.coat);
	CLEARCOAT_ROUGHNESS = net.coat > varnish ? max(net.coat_roughness, SMOOTHEST) : SMOOTHEST;
#endif
	EMISSION = ALBEDO * glow * own_light;
#ifdef NETWORK
	EMISSION += net.glow * own_light;
#elif defined(EXTRAS)
	EMISSION += texture(shine, AT(shine)).rgb * shine_color * own_light;
#endif
	SPECULAR = 0.5;
#ifdef NETWORK
	SPECULAR = net.shine;
#ifdef BRUSHED
	ANISOTROPY = net.brushed;
	ANISOTROPY_FLOW = vec2(cos(net.brush_turn * TAU), sin(net.brush_turn * TAU));
#endif
#endif
	if (shows > 0) {
		vec3 facing = NORMAL;
#if defined(BUMPS) && !defined(NETWORK)
		// As the engine does it afterwards.
		vec2 bump = NORMAL_MAP.xy * 2.0 - 1.0;
		facing = normalize(mix(NORMAL, TANGENT * bump.x + BINORMAL * bump.y + NORMAL * sqrt(max(0.0, 1.0 - dot(bump, bump))), bump_depth));
#endif
		EMISSION = data_of(ALBEDO, facing, VERTEX, INV_VIEW_MATRIX);
		ALBEDO = vec3(0.0);
		SPECULAR = METALLIC = CLEARCOAT = 0.0;
	}
#ifdef BAKE
	// Without what a look changes, since files say that by themselves.
	vec3 facing = mat3(VIEW_MATRIX) * net.normal;
	EMISSION = shows == 1 ? net.color : shows == 2 ? vec3(net.opacity, net.roughness, net.metal) : shows == 3 ? net.glow
		: shows == 4 ? vec3(net.coat, net.coat_roughness, 0.0) : vec3(dot(along, facing), dot(upward, facing), dot(NORMAL, facing)) * 0.5 + 0.5;
#endif
}
