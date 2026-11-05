shader_type canvas_item;

// Value-range bar under each visualization cell. Draws the same viridis ramp
// the earth shaders use; the numeric min/max labels beside it are plain C#
// Labels owned by Colorbar.cs.

void fragment() {
	float t = clamp(UV.x, 0.0, 1.0) * 4.0;
	vec3 c0 = vec3(0.2667, 0.0039, 0.3294);
	vec3 c1 = vec3(0.2314, 0.3216, 0.5451);
	vec3 c2 = vec3(0.1294, 0.5686, 0.5490);
	vec3 c3 = vec3(0.3647, 0.7843, 0.3882);
	vec3 c4 = vec3(0.9922, 0.9059, 0.1451);
	vec3 c;
	if (t < 1.0) { c = mix(c0, c1, t); }
	else if (t < 2.0) { c = mix(c1, c2, t - 1.0); }
	else if (t < 3.0) { c = mix(c2, c3, t - 2.0); }
	else { c = mix(c3, c4, t - 3.0); }
	COLOR = vec4(c, 1.0);
}
