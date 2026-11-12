shader_type canvas_item;

// Sphere earth view. Same data path as earth_equiangular.gdshader, but the
// "mesh" is still a static 2-D quad: the fragment shader casts a ray from the
// shared orbit camera (cam_dist, yaw/pitch, 50-degree FOV) through each pixel and shades
// the sphere hit point. Hover reads use EarthProjection.SphereInverse in C#
// with the SAME geometry; keep them in sync. Pixels missing the sphere are
// background. aspect (w/h of the drawn rect) is refreshed on resize.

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
uniform float cam_dist = 2.5;
uniform float tan_half_fov = 0.46630765815;
uniform float aspect = 1.0;
uniform float camera_yaw = 0.0;
uniform float camera_pitch = 0.0;
uniform vec3 color_missing : source_color = vec3(0.5, 0.5, 0.5);
uniform vec3 color_bg : source_color = vec3(0.09, 0.11, 0.14);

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
		vec2 ndc = UV * 2.0 - 1.0;
		vec3 dir = normalize(vec3(ndc.x * tan_half_fov * aspect, -ndc.y * tan_half_fov, -1.0));
		vec3 ro = vec3(0.0, 0.0, cam_dist);
		float half_b = cam_dist * dir.z;
		float disc = half_b * half_b - (cam_dist * cam_dist - 1.0);
		if (disc >= 0.0) {
			float t = -half_b - sqrt(disc);
			if (t >= 0.0) {
				vec3 p = ro + dir * t;
				float cy = cos(radians(camera_yaw)), sy = sin(radians(camera_yaw));
				float cp = cos(radians(camera_pitch)), sp = sin(radians(camera_pitch));
				float py = cp * p.y + sp * p.z;
				float pz = cp * p.z - sp * p.y;
				p = vec3(cy * p.x + sy * pz, py, cy * pz - sy * p.x);
				float r = length(p);
				float lat = degrees(asin(clamp(p.y / r, -1.0, 1.0)));
				float lon = mod(degrees(atan(p.x, p.z)), 360.0);
				vec2 lv = grid_lookup(lat, lon);
				if (lv.y > 0.5) {
					float tt = (v_max > v_min) ? clamp((lv.x - v_min) / (v_max - v_min), 0.0, 1.0) : 0.5;
					col = viridis(tt);
				} else {
					col = color_missing;
				}
			}
		}
	}
	COLOR = vec4(col, 1.0);
}
