// A case for a small device: a box with a lid, screw posts and a cutout for a connector.
// Units: millimetres. Change the parameters below; the model is rebuilt after each change.
// Export it with Model ▾ › Export… as STL or 3MF for the slicer.

$fn = 48;                 // smoothness of round shapes (raise it for the final export)

// ---- Parameters ----
inner   = [60, 40, 22];   // inside room for the device: width, depth, height
wall    = 2.0;            // wall thickness
floor_t = 1.6;            // thickness of the floor and the lid
corner  = 3;              // outside corner radius
post_d  = 6;              // diameter of the screw posts
screw_d = 2.4;            // hole for an M2.5 screw (self-tapping) or a brass insert
lid_lip = 1.2;            // height of the lip that keeps the lid in place
gap     = 0.25;           // play between the lid's lip and the walls, for printing

cutout  = [12, 6];        // a connector opening in the front wall: width, height
cutout_x = 0;             // where it sits along the front wall (0 = centre)

part = "both";            // "box", "lid" or "both" (side by side)

// ---- Derived sizes ----
outer = [inner.x + 2 * wall, inner.y + 2 * wall, inner.z + floor_t];

// A box with rounded vertical edges
module rounded_box(size, r) {
    hull()
        for (x = [r, size.x - r], y = [r, size.y - r])
            translate([x, y, 0]) cylinder(h = size.z, r = r);
}

// Positions of the four posts, inside the corners
function post_positions() = [
    for (x = [wall + post_d / 2, outer.x - wall - post_d / 2])
        for (y = [wall + post_d / 2, outer.y - wall - post_d / 2]) [x, y]
];

module box() {
    difference() {
        rounded_box(outer, corner);
        // the room inside
        translate([wall, wall, floor_t]) rounded_box([inner.x, inner.y, inner.z + 1], corner - wall);
        // the connector opening in the front wall
        translate([outer.x / 2 + cutout_x - cutout.x / 2, -1, floor_t + 1])
            cube([cutout.x, wall + 2, cutout.y]);
    }
    // the screw posts, with their holes
    for (p = post_positions())
        translate([p.x, p.y, floor_t - 0.01]) difference() {
            cylinder(h = inner.z, d = post_d);
            translate([0, 0, inner.z - 8]) cylinder(h = 9, d = screw_d);
        }
}

module lid() {
    difference() {
        union() {
            // the plate
            rounded_box([outer.x, outer.y, floor_t], corner);
            // the lip that goes inside the walls
            translate([wall + gap, wall + gap, floor_t - 0.01])
                difference() {
                    rounded_box([inner.x - 2 * gap, inner.y - 2 * gap, lid_lip], max(corner - wall - gap, 0.5));
                    translate([wall, wall, -1]) rounded_box([inner.x - 2 * gap - 2 * wall, inner.y - 2 * gap - 2 * wall, lid_lip + 2], 0.5);
                }
        }
        // screw holes through the lid, matching the posts
        for (p = post_positions())
            translate([p.x, p.y, -1]) cylinder(h = floor_t + lid_lip + 2, d = screw_d + 0.6);
    }
}

if (part == "box" || part == "both") box();
if (part == "lid") lid();
if (part == "both") translate([outer.x + 10, 0, 0]) lid();
