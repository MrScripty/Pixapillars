// What a network of nodes works with. The nodes' names and results are those of MaterialX 1.39.
#include "noise.gdshaderinc"

/*
Color transform functions.

These functions are modified versions of the tone operators found in Open Shading Language:
github.com/imageworks/OpenShadingLanguage/blob/master/src/liboslexec/opcolor.cpp

It contains the subset of tone operators needed to implement the MaterialX
standard library. The modifications are for conversions from C++ to GLSL.

Original copyright notice:
------------------------------------------------------------------------
Copyright (c) 2009-2010 Sony Pictures Imageworks Inc., et al.
All Rights Reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:
* Redistributions of source code must retain the above copyright
  notice, this list of conditions and the following disclaimer.
* Redistributions in binary form must reproduce the above copyright
  notice, this list of conditions and the following disclaimer in the
  documentation and/or other materials provided with the distribution.
* Neither the name of Sony Pictures Imageworks nor the names of its
  contributors may be used to endorse or promote products derived from
  this software without specific prior written permission.
THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
------------------------------------------------------------------------
*/

vec3 mx_hsvtorgb(vec3 hsv)
{
	// Reference for this technique: Foley & van Dam
	float h = hsv.x; float s = hsv.y; float v = hsv.z;
	if (s < 0.0001) {
	  return vec3(v, v, v);
	} else {
		h = 6.0 * (h - floor(h));  // expand to [0..6)
		int hi = int(trunc(h));
		float f = h - float(hi);
		float p = v * (1.0-s);
		float q = v * (1.0-s*f);
		float t = v * (1.0-s*(1.0-f));
		if (hi == 0)
			return vec3(v, t, p);
		else if (hi == 1)
			return vec3(q, v, p);
		else if (hi == 2)
			return vec3(p, v, t);
		else if (hi == 3)
			return vec3(p, q, v);
		else if (hi == 4)
			return vec3(t, p, v);
		return vec3(v, p, q);
	}
}


vec3 mx_rgbtohsv(vec3 c)
{
	// See Foley & van Dam
	float r = c.x; float g = c.y; float b = c.z;
	float mincomp = min(r, min(g, b));
	float maxcomp = max(r, max(g, b));
	float delta = maxcomp - mincomp;  // chroma
	float h, s, v;
	v = maxcomp;
	if (maxcomp > 0.0)
		s = delta / maxcomp;
	else s = 0.0;
	if (s <= 0.0)
		h = 0.0;
	else {
		if      (r >= maxcomp) h = (g-b) / delta;
		else if (g >= maxcomp) h = 2.0 + (b-r) / delta;
		else                   h = 4.0 + (r-g) / delta;
		h *= (1.0/6.0);
		if (h < 0.0)
			h += 1.0;
	}
	return vec3(h, s, v);
}

// The spot of the surface that is drawn. Directions are the scene's, except where it says otherwise.
struct Spot {
	vec2 uv; // from the lower left, unlike the engine's
	vec3 point; // from the middle of the object's foot, with its longest edge as 1
	vec3 world;
	vec3 normal;
	vec3 own_normal; // in the object's own measure
	vec3 tangent;
	vec3 bitangent;
	vec3 view; // to the camera
	vec3 color; // painted on the object
#ifdef FILE_HOME
	vec3 file_point; // in the measure of the file that the object came from
	vec3 file_normal;
#endif
};

// The same for a material that came with the object.
Spot n_in_file(Spot spot) {
#ifdef FILE_HOME
	spot.point = spot.file_point;
	spot.own_normal = spot.file_normal;
#endif
	return spot;
}

// What a surface is made of.
struct Made {
	vec3 color;
	float metal;
	float roughness;
	float shine; // as the engine counts it: 0.5 is usual
	float brushed;
	float brush_turn;
	float coat;
	float coat_roughness;
	vec3 glow;
	float opacity;
	vec3 normal;
};

float n_luminance(vec3 c) {
	return dot(c, vec3(0.2722287, 0.6740818, 0.0536895));
}

vec2 n_flipped(vec2 uv) {
	return vec2(uv.x, 1.0 - uv.y);
}

float n_step(float edge, float x) {
	float width = length(vec2(dFdx(x), dFdy(x))) * 0.70710678;
	return width > 0.0 ? smoothstep(edge - width, edge + width, x) : step(edge, x);
}

vec2 n_turned(vec2 p, float degrees) {
	float s = sin(radians(degrees));
	float c = cos(radians(degrees));
	return vec2(c * p.x + s * p.y, c * p.y - s * p.x);
}

vec3 n_turned_around(vec3 p, float degrees, vec3 axis) {
	float s = sin(radians(degrees));
	float c = cos(radians(degrees));
	vec3 a = axis / max(length(axis), 1e-8);
	return p * c + cross(p, a) * s + a * dot(a, p) * (1.0 - c);
}

float n_over(float a, float b) {
	return b == 0.0 ? 0.0 : a / b;
}

vec2 n_over(vec2 a, vec2 b) {
	return vec2(n_over(a.x, b.x), n_over(a.y, b.y));
}

vec3 n_over(vec3 a, vec3 b) {
	return vec3(n_over(a.x, b.x), n_over(a.y, b.y), n_over(a.z, b.z));
}

float n_rest(float a, float b) {
	return b == 0.0 ? 0.0 : mod(a, b);
}

vec2 n_rest(vec2 a, vec2 b) {
	return vec2(n_rest(a.x, b.x), n_rest(a.y, b.y));
}

vec3 n_rest(vec3 a, vec3 b) {
	return vec3(n_rest(a.x, b.x), n_rest(a.y, b.y), n_rest(a.z, b.z));
}

vec2 n_place(vec2 uv, vec2 pivot, vec2 extent, float degrees, vec2 shift) {
	return n_turned(n_over(uv - pivot, extent), degrees) - shift + pivot;
}

float n_facing(vec3 view, vec3 normal, float edges) {
	float facing = abs(dot(view, normal));
	return edges > 0.5 ? 1.0 - facing : facing;
}

vec3 n_normal(Spot spot, vec3 image, float amount) {
	vec3 bent = dot(image, image) == 0.0 ? vec3(0.0, 0.0, 1.0) : image * 2.0 - 1.0;
	bent = spot.tangent * bent.x * amount + spot.bitangent * bent.y * amount + spot.normal * bent.z;
	return bent / max(length(bent), 1e-8);
}

// Height counts in the measure of points, so bumps don't depend on how images lie on the object.
vec3 n_bump(Spot spot, float height, float amount) {
	vec3 across = dFdx(spot.world);
	vec3 up = dFdy(spot.world);
	float extent = (length(across) + length(up)) / max(length(dFdx(spot.point)) + length(dFdy(spot.point)), 1e-12);
	vec2 rise = vec2(dFdxFine(height), dFdyFine(height)) * amount * extent;
	vec3 a = cross(up, spot.normal);
	vec3 b = cross(spot.normal, across);
	float area = dot(across, a);
	vec3 bent = abs(area) * spot.normal - sign(area) * (rise.x * a + rise.y * b);
	return dot(bent, bent) > 0.0 ? normalize(bent) : spot.normal;
}

// How much an image that is thrown on the object from three sides counts from each.
vec3 n_sides(vec3 normal, float blend) {
	vec3 sides = pow(abs(normal), vec3(1.0 / max(blend, 0.01)));
	return sides / max(sides.x + sides.y + sides.z, 1e-8);
}

float n_noise2_float(vec2 p) {
	return mx_perlin_noise_float(p);
}

vec2 n_noise2_vec2(vec2 p) {
	return mx_perlin_noise_vec3(p).xy;
}

vec3 n_noise2_vec3(vec2 p) {
	return mx_perlin_noise_vec3(p);
}

float n_noise3_float(vec3 p) {
	return mx_perlin_noise_float(p);
}

vec2 n_noise3_vec2(vec3 p) {
	return mx_perlin_noise_vec3(p).xy;
}

vec3 n_noise3_vec3(vec3 p) {
	return mx_perlin_noise_vec3(p);
}

float n_clouds2_float(vec2 p, int octaves, float finer, float fainter) {
	return mx_fractal2d_noise_float(p, octaves, finer, fainter);
}

vec2 n_clouds2_vec2(vec2 p, int octaves, float finer, float fainter) {
	return vec2(mx_fractal2d_noise_float(p, octaves, finer, fainter), mx_fractal2d_noise_float(p + vec2(19.0, 193.0), octaves, finer, fainter));
}

vec3 n_clouds2_vec3(vec2 p, int octaves, float finer, float fainter) {
	return mx_fractal2d_noise_vec3(p, octaves, finer, fainter);
}

float n_clouds3_float(vec3 p, int octaves, float finer, float fainter) {
	return mx_fractal3d_noise_float(p, octaves, finer, fainter);
}

vec2 n_clouds3_vec2(vec3 p, int octaves, float finer, float fainter) {
	return vec2(mx_fractal3d_noise_float(p, octaves, finer, fainter), mx_fractal3d_noise_float(p + vec3(19.0, 193.0, 17.0), octaves, finer, fainter));
}

vec3 n_clouds3_vec3(vec3 p, int octaves, float finer, float fainter) {
	return mx_fractal3d_noise_vec3(p, octaves, finer, fainter);
}

float n_checks(vec2 p) {
	return mod(floor(p.x) + floor(p.y), 2.0);
}

// Moves every other row by half.
vec2 n_rows(vec2 p, float staggered) {
	return staggered > 0.5 && mod(p.y, 2.0) > 1.0 ? p + vec2(0.5, 0.0) : p;
}

float n_grid(vec2 p, float thickness, float staggered) {
	vec2 off = abs(mod(n_rows(p, staggered), 1.0) * 2.0 - 1.0);
	return max(off.x, off.y) > 1.0 - thickness ? 0.0 : 1.0;
}

float n_line(vec2 p, vec2 a, vec2 b, float reach) {
	vec2 d = b - a;
	vec2 off = p - a - d * clamp(dot(p - a, d) / dot(d, d), 0.0, 1.0);
	return dot(off, off) > reach * reach ? 0.0 : 1.0;
}

float n_hatch(vec2 p, float thickness, float staggered) {
	vec2 at = mod(n_rows(p, staggered), 1.0) * 2.0 - 1.0;
	return max(n_line(at, vec2(1.0), vec2(-1.0), thickness), n_line(at, vec2(-1.0, 1.0), vec2(1.0, -1.0), thickness));
}

float n_circle(vec2 p, float reach) {
	return dot(p, p) > reach * reach ? 0.0 : 1.0;
}

float n_dots(vec2 p, float extent, float staggered) {
	if (staggered < 0.5) {
		return n_circle(mod(p, 1.0) * 2.0 - 1.0, extent);
	}
	float x = mod(p.x + (mod(p.y, 1.73205) > 0.866025 ? 0.5 : 0.0), 1.0);
	float y = mod(p.y, 0.866025);
	return max(max(n_circle(vec2(x, y), extent * 0.5), n_circle(vec2(1.0 - x, y), extent * 0.5)), n_circle(vec2(x - 0.5, 0.866025 - y), extent * 0.5));
}

vec3 n_hsv(vec3 c, vec3 amount) {
	vec3 hsv = mx_rgbtohsv(c);
	return mx_hsvtorgb(vec3(hsv.x + amount.x, hsv.y * amount.y, hsv.z * amount.z));
}

float n_overlay(float fg, float bg) {
	return bg >= 0.5 ? 1.0 - 2.0 * (1.0 - bg) * (1.0 - fg) : 2.0 * fg * bg;
}

vec3 n_overlay(vec3 fg, vec3 bg) {
	return vec3(n_overlay(fg.x, bg.x), n_overlay(fg.y, bg.y), n_overlay(fg.z, bg.z));
}

float n_burn(float fg, float bg) {
	return abs(fg) < 1e-8 ? 0.0 : 1.0 - (1.0 - bg) / fg;
}

vec3 n_burn(vec3 fg, vec3 bg) {
	return vec3(n_burn(fg.x, bg.x), n_burn(fg.y, bg.y), n_burn(fg.z, bg.z));
}

float n_dodge(float fg, float bg) {
	return abs(1.0 - fg) < 1e-8 ? 0.0 : bg / (1.0 - fg);
}

vec3 n_dodge(vec3 fg, vec3 bg) {
	return vec3(n_dodge(fg.x, bg.x), n_dodge(fg.y, bg.y), n_dodge(fg.z, bg.z));
}

Made n_surface(Spot spot, float base, vec3 tone, float metalness, float specular, float rough, float ior, float brushing, float brush_turn, float glass, float inside, vec3 inside_color,
		float fuzz, vec3 fuzz_color, float fuzz_roughness, float coat, vec3 coat_color, float coat_roughness, float glowing, vec3 glow_color, vec3 opacity, vec3 normal) {
	Made made;
	made.color = clamp(mix(tone, inside_color, clamp(inside, 0.0, 1.0)) * base * mix(vec3(1.0), coat_color, clamp(coat, 0.0, 1.0)), 0.0, 1.0);
	// Fibers stand up and catch the light where the surface is seen from the side.
	float edge = pow(1.0 - clamp(abs(dot(spot.view, normal)), 0.0, 1.0), mix(6.0, 1.5, clamp(fuzz_roughness, 0.0, 1.0)));
	made.color = mix(made.color, clamp(fuzz_color, 0.0, 1.0), clamp(fuzz, 0.0, 1.0) * edge);
	made.metal = clamp(metalness, 0.0, 1.0);
	made.roughness = clamp(rough, 0.0, 1.0);
	float mirrored = (ior - 1.0) / (ior + 1.0);
	made.shine = clamp(sqrt(max(mirrored * mirrored * specular / 0.16, 0.0)), 0.0, 1.0);
	made.brushed = clamp(brushing, 0.0, 1.0);
	made.brush_turn = brush_turn;
	made.coat = clamp(coat, 0.0, 1.0);
	made.coat_roughness = clamp(coat_roughness, 0.0, 1.0);
	made.glow = max(glowing * glow_color, vec3(0.0));
	made.opacity = clamp(n_luminance(opacity), 0.0, 1.0) * (1.0 - 0.9 * clamp(glass, 0.0, 1.0) * (1.0 - made.metal));
	made.normal = normal;
	return made;
}

// A color that is seen as it is, whatever light there is.
Made n_seen(Spot spot, vec3 tone, vec3 normal) {
	Made made = n_surface(spot, 0.0, vec3(0.0), 0.0, 0.0, 1.0, 1.5, 0.0, 0.0, 0.0, 0.0, vec3(0.0), 0.0, vec3(0.0), 0.0, 0.0, vec3(1.0), 0.0, 1.0, tone, vec3(1.0), normal);
	return made;
}

Made n_mixed(Made a, Made b, float t) {
	Made made;
	made.color = mix(a.color, b.color, t);
	made.metal = mix(a.metal, b.metal, t);
	made.roughness = mix(a.roughness, b.roughness, t);
	made.shine = mix(a.shine, b.shine, t);
	made.brushed = mix(a.brushed, b.brushed, t);
	made.brush_turn = mix(a.brush_turn, b.brush_turn, t);
	made.coat = mix(a.coat, b.coat, t);
	made.coat_roughness = mix(a.coat_roughness, b.coat_roughness, t);
	made.glow = mix(a.glow, b.glow, t);
	made.opacity = mix(a.opacity, b.opacity, t);
	vec3 normal = mix(a.normal, b.normal, t);
	made.normal = dot(normal, normal) > 1e-8 ? normalize(normal) : a.normal;
	return made;
}
