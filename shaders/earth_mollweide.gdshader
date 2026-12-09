shader_type canvas_item;

// Mollweide earth view. Same data path as earth_equiangular.gdshader; only
// the inverse projection differs. Pixels outside the ellipse are background.

uniform sampler2DArray data_tex;
uniform int layer_index = 0;
uniform bool has_data = false;
uniform float v_min = 0.0;
uniform float v_max = 1.0;
uniform float lat_first = 90.0;
uniform float lat_inv_step = -0.0444444444;
uniform float lon_first = 0.0;
uniform float lon_inv_step = 0.0444444444;
uniform int grid_w = 16;
uniform int grid_h = 9;
uniform vec3 color_missing : source_color = vec3(0.5, 0.5, 0.5);
uniform vec3 color_bg : source_color = vec3(0.09, 0.11, 0.14);
// Shared planar zoom/pan (A-31): screen UV -> map UV. Same formula as
// MapView.ToMap in C# (scripts/Core/MapView.cs); keep them in sync.
uniform float map_zoom = 1.0;
uniform vec2 map_center = vec2(0.5, 0.5);
vec2 map_uv(vec2 screen_uv) { return map_center + (screen_uv - 0.5) / map_zoom; }

// Viridis stops (A-9). Keep identical in every earth_*.gdshader + colorbar.
vec3 viridis(float t) {
	t = clamp(t, 0.0, 1.0) * 4.0;
	vec3 c0 = vec3(0.2667, 0.0039, 0.3294);
	vec3 c1 = vec3(0.2314, 0.3216, 0.5451);
	vec3 c2 = vec3(0.1294, 0.5686, 0.5490);
	vec3 c3 = vec3(0.3647, 0.7843, 0.3882);
	vec3 c4 = vec3(0.9922, 0.9059, 0.1451);
	if (t < 1.0) { return mix(c0, c1, t); }
	if (t < 2.0) { return mix(c1, c2, t - 1.0); }
	if (t < 3.0) { return mix(c2, c3, t - 2.0); }
	return mix(c3, c4, t - 3.0);
}

vec2 grid_lookup(float lat, float lon) {
	float dlon = mod(lon - lon_first, 360.0);
	int loi = int(round(dlon * lon_inv_step));
	loi = ((loi % grid_w) + grid_w) % grid_w;
	int lai = int(round((lat - lat_first) * lat_inv_step));
	if (lai < 0 || lai >= grid_h) { return vec2(0.0, 0.0); }
	vec2 suv = (vec2(float(loi), float(lai)) + 0.5) / vec2(float(grid_w), float(grid_h));
	float v = texture(data_tex, vec3(suv, float(layer_index))).r;
	if (isnan(v)) { return vec2(0.0, 0.0); }
	return vec2(v, 1.0);
}

void fragment() {
	vec3 col = color_bg;
	if (has_data) {
		const float SQRT2 = 1.41421356237;
		vec2 uv = map_uv(UV);
		float x = (uv.x * 2.0 - 1.0) * PI;
		float y = (0.5 - uv.y) * 2.0 * SQRT2;
		if (abs(y) <= SQRT2 + 0.000001) {
			float theta = asin(clamp(y / SQRT2, -1.0, 1.0));
			float lat = degrees(asin(clamp((2.0 * theta + sin(2.0 * theta)) / PI, -1.0, 1.0)));
			float c = cos(theta);
			float lon = 0.0;
			bool ok = true;
			if (abs(c) < 0.000001) {
				ok = abs(x) < 0.000001;
			} else {
				lon = degrees(x * PI / (2.0 * SQRT2 * c));
				ok = lon >= -180.0001 && lon <= 180.0001;
			}
			if (ok) {
				vec2 lv = grid_lookup(lat, mod(lon, 360.0));
				if (lv.y > 0.5) {
					float t = (v_max > v_min) ? clamp((lv.x - v_min) / (v_max - v_min), 0.0, 1.0) : 0.5;
					col = viridis(t);
				} else {
					col = color_missing;
				}
			}
		}
	}
	COLOR = vec4(col, 1.0);
}
