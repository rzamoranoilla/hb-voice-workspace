"""
view_opengl.py — a native OpenGL viewer for the meshes this folder's models compile to.

HB shows the model in its own 3D preview; this script is the starting point for rendering it
with the computer's OpenGL instead: lights, materials, textures, animations, anything the
preview does not do. Change it freely, or ask Claude in the terminal to.

    py view_opengl.py                              shows .cad-build\\main.stl
    py view_opengl.py part.stl                     shows a mesh (STL, binary or ASCII, or OBJ)
    py view_opengl.py part.stl --color 4C8BF5      a colour, as hex
    py view_opengl.py part.stl --texture wood.png  an image projected onto the faces (triplanar)
    py view_opengl.py part.stl --snapshot out.png  renders one frame to a PNG and quits

Mouse: left drag turns the model, right drag (or Shift + left) pans, the wheel zooms.
Keys: F fits the view, W wireframe, G the grid, 0/1/3/7 the standard views, Esc quits.

Needs:  py -m pip install pyglet numpy
"""

import argparse
import math
import os
import struct
import sys

try:
    import numpy as np
    import pyglet
    from pyglet.gl import (GL_BLEND, GL_COLOR_BUFFER_BIT, GL_CULL_FACE, GL_DEPTH_BUFFER_BIT, GL_DEPTH_TEST, GL_FILL,
                           GL_FRONT_AND_BACK, GL_LINE, GL_LINES, GL_MULTISAMPLE, GL_ONE_MINUS_SRC_ALPHA, GL_SRC_ALPHA,
                           GL_TEXTURE0, GL_TRIANGLES, glActiveTexture, glBindTexture, glBlendFunc, glClearColor,
                           glDisable, glEnable, glPolygonMode, glViewport)
    from pyglet.graphics.shader import Shader, ShaderProgram
    from pyglet.math import Mat4, Vec3
except ImportError as missing:
    print(f"A library is missing ({missing.name}). Install the viewer's libraries with:\n\n    py -m pip install pyglet numpy\n")
    sys.exit(2)


# ---------------------------------------------------------------- meshes

def load_stl(path):
    """Triangles of an STL file, binary or ASCII, as an (n, 3, 3) float array."""
    with open(path, "rb") as f:
        data = f.read()
    is_ascii = data[:5] == b"solid" and b"facet" in data[:1024]
    if not is_ascii and len(data) >= 84:
        count = struct.unpack_from("<I", data, 80)[0]
        if 84 + count * 50 == len(data):
            records = np.frombuffer(data, dtype=np.dtype([("n", "<f4", 3), ("v", "<f4", (3, 3)), ("a", "<u2")]), count=count, offset=84)
            return records["v"].astype(np.float32)
    vertices = []
    for line in data.decode("ascii", "replace").splitlines():
        parts = line.split()
        if len(parts) == 4 and parts[0] == "vertex":
            vertices.append([float(parts[1]), float(parts[2]), float(parts[3])])
    triangles = np.array(vertices, dtype=np.float32)
    return triangles[: len(triangles) // 3 * 3].reshape(-1, 3, 3)


def load_obj(path):
    """Triangles of a Wavefront OBJ file (polygons are split into fans)."""
    points, faces = [], []
    with open(path, "r", encoding="utf-8", errors="replace") as f:
        for line in f:
            parts = line.split()
            if not parts:
                continue
            if parts[0] == "v" and len(parts) >= 4:
                points.append([float(parts[1]), float(parts[2]), float(parts[3])])
            elif parts[0] == "f" and len(parts) >= 4:
                ids = [int(p.split("/")[0]) for p in parts[1:]]
                ids = [i - 1 if i > 0 else len(points) + i for i in ids]
                for k in range(1, len(ids) - 1):
                    faces.append([ids[0], ids[k], ids[k + 1]])
    pts = np.array(points, dtype=np.float32)
    return pts[np.array(faces, dtype=np.int64)] if faces else np.zeros((0, 3, 3), np.float32)


def load_mesh(path):
    triangles = load_obj(path) if path.lower().endswith(".obj") else load_stl(path)
    if len(triangles) == 0:
        raise ValueError("the file has no triangles")
    a, b, c = triangles[:, 0], triangles[:, 1], triangles[:, 2]
    normals = np.cross(b - a, c - a)
    lengths = np.linalg.norm(normals, axis=1, keepdims=True)
    normals = np.where(lengths > 0, normals / np.maximum(lengths, 1e-12), [0, 0, 1]).astype(np.float32)
    normals = np.repeat(normals[:, None, :], 3, axis=1)  # flat shading: one normal per face, on each of its corners
    return triangles.reshape(-1, 3), normals.reshape(-1, 3)


# ---------------------------------------------------------------- shaders

VERTEX = """
#version 330 core
in vec3 position;
in vec3 normal;
uniform mat4 u_view_projection;
uniform mat4 u_model;
out vec3 v_world;
out vec3 v_normal;
void main() {
    vec4 world = u_model * vec4(position, 1.0);
    v_world = world.xyz;
    v_normal = mat3(u_model) * normal;
    gl_Position = u_view_projection * world;
}
"""

FRAGMENT = """
#version 330 core
in vec3 v_world;
in vec3 v_normal;
uniform vec3 u_color;
uniform vec3 u_eye;
uniform vec3 u_light_dir;
uniform float u_use_texture;
uniform float u_texture_scale;   // millimetres per repeat of the image
uniform sampler2D u_texture;
out vec4 fragColor;

// Triplanar mapping: the image is projected along the three axes and blended by the normal,
// so any shape gets a texture without UV coordinates.
vec3 triplanar(vec3 p, vec3 n) {
    vec3 w = pow(abs(n), vec3(4.0));
    w /= (w.x + w.y + w.z);
    vec3 s = p / u_texture_scale;
    vec3 x = texture(u_texture, s.yz).rgb;
    vec3 y = texture(u_texture, s.xz).rgb;
    vec3 z = texture(u_texture, s.xy).rgb;
    return x * w.x + y * w.y + z * w.z;
}

void main() {
    vec3 n = normalize(v_normal);
    vec3 eye = normalize(u_eye - v_world);
    if (!gl_FrontFacing) n = -n;
    vec3 base = mix(u_color, triplanar(v_world, n), u_use_texture);
    vec3 light = normalize(u_light_dir);
    float diffuse = max(dot(n, light), 0.0);
    float fill = max(dot(n, normalize(vec3(-0.6, 0.5, 0.3))), 0.0) * 0.35;
    vec3 half_dir = normalize(light + eye);
    float specular = pow(max(dot(n, half_dir), 0.0), 48.0) * 0.35;
    vec3 color = base * (0.22 + 0.78 * diffuse + fill) + vec3(specular);
    fragColor = vec4(pow(color, vec3(1.0 / 2.2)), 1.0);
}
"""

GRID_VERTEX = """
#version 330 core
in vec3 position;
in vec4 color;
uniform mat4 u_view_projection;
out vec4 v_color;
void main() { v_color = color; gl_Position = u_view_projection * vec4(position, 1.0); }
"""

GRID_FRAGMENT = """
#version 330 core
in vec4 v_color;
out vec4 fragColor;
void main() { fragColor = v_color; }
"""


# ---------------------------------------------------------------- the viewer

class Viewer(pyglet.window.Window):
    def __init__(self, mesh_path, color, texture_path, texture_scale, snapshot, size, wireframe):
        config = pyglet.gl.Config(double_buffer=True, depth_size=24, sample_buffers=1, samples=4, major_version=3, minor_version=3)
        try:
            super().__init__(size[0], size[1], caption=os.path.basename(mesh_path) + " — OpenGL", resizable=True, config=config)
        except pyglet.window.NoSuchConfigException:
            config = pyglet.gl.Config(double_buffer=True, depth_size=24, major_version=3, minor_version=3)
            super().__init__(size[0], size[1], caption=os.path.basename(mesh_path) + " — OpenGL", resizable=True, config=config)
        self.snapshot = snapshot
        self.wireframe = wireframe
        self.show_grid = True

        positions, normals = load_mesh(mesh_path)
        self.triangle_count = len(positions) // 3
        low, high = positions.min(axis=0), positions.max(axis=0)
        self.center = Vec3(*((low + high) / 2))
        self.radius = float(np.linalg.norm(high - low) / 2) or 1.0
        self.size_mm = high - low
        self.floor_z = float(min(0.0, low[2]))

        self.program = ShaderProgram(Shader(VERTEX, "vertex"), Shader(FRAGMENT, "fragment"))
        self.mesh = self.program.vertex_list(len(positions), GL_TRIANGLES,
                                             position=("f", positions.ravel().tolist()),
                                             normal=("f", normals.ravel().tolist()))
        self.program["u_color"] = color
        self.program["u_model"] = Mat4()
        self.program["u_light_dir"] = Vec3(0.5, -0.7, 0.9)
        self.program["u_texture_scale"] = float(texture_scale)
        self.texture = None
        if texture_path:
            image = pyglet.image.load(texture_path)
            self.texture = image.get_texture()
            self.program["u_texture"] = 0
            self.program["u_use_texture"] = 1.0
        else:
            self.program["u_use_texture"] = 0.0

        self.grid_program = ShaderProgram(Shader(GRID_VERTEX, "vertex"), Shader(GRID_FRAGMENT, "fragment"))
        self.grid = self.make_grid()

        # Orbit camera: angles around the model's centre and the distance to it
        self.yaw, self.pitch = math.radians(-50), math.radians(30)
        self.distance = self.fit_distance()
        self.target = Vec3(*self.center)

        glClearColor(0.086, 0.086, 0.086, 1.0)
        glEnable(GL_DEPTH_TEST)
        glEnable(GL_MULTISAMPLE)
        glDisable(GL_CULL_FACE)
        glEnable(GL_BLEND)
        glBlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA)
        print(f"{os.path.basename(mesh_path)}: {self.triangle_count:,} triangles, "
              f"{self.size_mm[0]:.2f} x {self.size_mm[1]:.2f} x {self.size_mm[2]:.2f} mm")
        if snapshot:
            pyglet.clock.schedule_once(self.take_snapshot, 0.3)

    # ---- geometry helpers ----
    def make_grid(self):
        span = float(max(self.size_mm.max(), 10.0))
        step = 1.0 if span <= 30 else 10.0 if span <= 300 else 100.0
        count = int(math.ceil(span * 1.6 / step / 10) * 10)
        extent = count * step / 2
        cx, cy = float(self.center.x), float(self.center.y)
        lines, colors = [], []
        for i in range(-count // 2, count // 2 + 1):
            d = i * step
            strong = (i % 10 == 0)
            c = (0.30, 0.30, 0.30, 1.0) if strong else (0.17, 0.17, 0.17, 1.0)
            lines += [cx + d, cy - extent, self.floor_z, cx + d, cy + extent, self.floor_z]
            lines += [cx - extent, cy + d, self.floor_z, cx + extent, cy + d, self.floor_z]
            colors += c * 4
        # the axes at the origin
        a = extent * 0.25
        lines += [0, 0, self.floor_z, a, 0, self.floor_z, 0, 0, self.floor_z, 0, a, self.floor_z, 0, 0, self.floor_z, 0, 0, self.floor_z + a]
        colors += (1.0, 0.35, 0.35, 1.0) * 2 + (0.35, 1.0, 0.45, 1.0) * 2 + (0.4, 0.6, 1.0, 1.0) * 2
        return self.grid_program.vertex_list(len(lines) // 3, GL_LINES, position=("f", lines), color=("f", colors))

    def fit_distance(self):
        return self.radius / math.sin(math.radians(40 / 2)) * 1.15

    def eye(self):
        cp = math.cos(self.pitch)
        return self.target + Vec3(cp * math.cos(self.yaw), cp * math.sin(self.yaw), math.sin(self.pitch)) * self.distance

    def view_projection(self):
        aspect = self.width / max(self.height, 1)
        near, far = max(self.distance / 1000, 0.01), self.distance * 20 + self.radius * 10
        projection = Mat4.perspective_projection(aspect, near, far, 40)
        view = Mat4.look_at(self.eye(), self.target, Vec3(0, 0, 1))
        return projection @ view

    # ---- drawing ----
    def on_draw(self):
        self.clear()
        glViewport(0, 0, *self.get_framebuffer_size())
        vp = self.view_projection()
        if self.show_grid:
            self.grid_program["u_view_projection"] = vp
            self.grid_program.use()
            self.grid.draw(GL_LINES)
            self.grid_program.stop()
        self.program["u_view_projection"] = vp
        self.program["u_eye"] = self.eye()
        if self.texture is not None:
            glActiveTexture(GL_TEXTURE0)
            glBindTexture(self.texture.target, self.texture.id)
        glPolygonMode(GL_FRONT_AND_BACK, GL_LINE if self.wireframe else GL_FILL)
        self.program.use()
        self.mesh.draw(GL_TRIANGLES)
        self.program.stop()
        glPolygonMode(GL_FRONT_AND_BACK, GL_FILL)

    def take_snapshot(self, _dt):
        self.on_draw()
        pyglet.image.get_buffer_manager().get_color_buffer().save(self.snapshot)
        print("Saved", self.snapshot)
        pyglet.app.exit()

    # ---- interaction ----
    def on_mouse_drag(self, x, y, dx, dy, buttons, modifiers):
        pan = buttons & pyglet.window.mouse.RIGHT or (modifiers & pyglet.window.key.MOD_SHIFT)
        if pan:
            scale = self.distance * 0.0016
            right = Vec3(-math.sin(self.yaw), math.cos(self.yaw), 0)
            up = Vec3(0, 0, 1)
            self.target = self.target - right * (dx * scale) - up * (dy * scale)
        else:
            self.yaw -= dx * 0.008
            self.pitch = max(-math.pi / 2 + 0.01, min(math.pi / 2 - 0.01, self.pitch + dy * 0.008))

    def on_mouse_scroll(self, x, y, scroll_x, scroll_y):
        self.distance *= 0.9 ** scroll_y
        self.distance = max(self.radius * 0.05, min(self.radius * 200, self.distance))

    def on_key_press(self, symbol, modifiers):
        key = pyglet.window.key
        if symbol == key.ESCAPE:
            self.close()
        elif symbol == key.F:
            self.target = Vec3(*self.center)
            self.distance = self.fit_distance()
        elif symbol == key.W:
            self.wireframe = not self.wireframe
        elif symbol == key.G:
            self.show_grid = not self.show_grid
        elif symbol in (key._0, key.NUM_0):
            self.yaw, self.pitch = math.radians(-50), math.radians(30)
        elif symbol in (key._7, key.NUM_7):
            self.yaw, self.pitch = math.radians(-90), math.radians(89.9)
        elif symbol in (key._1, key.NUM_1):
            self.yaw, self.pitch = math.radians(-90), 0.0
        elif symbol in (key._3, key.NUM_3):
            self.yaw, self.pitch = 0.0, 0.0


def parse_color(text):
    text = text.lstrip("#")
    if len(text) != 6:
        raise argparse.ArgumentTypeError("a colour is six hex digits, such as E8C547")
    return Vec3(*(int(text[i:i + 2], 16) / 255 for i in (0, 2, 4)))


def default_mesh():
    here = os.path.dirname(os.path.abspath(__file__))
    built = os.path.join(here, ".cad-build", "main.stl")
    if os.path.exists(built):
        return built
    for name in sorted(os.listdir(here)):
        if name.lower().endswith((".stl", ".obj")):
            return os.path.join(here, name)
    return None


def main():
    parser = argparse.ArgumentParser(description="Shows a mesh with the computer's OpenGL.")
    parser.add_argument("mesh", nargs="?", help="an STL or OBJ file (default: .cad-build\\main.stl)")
    parser.add_argument("--color", type=parse_color, default=parse_color("E8C547"), help="the material colour, as hex")
    parser.add_argument("--texture", help="an image to project onto the faces")
    parser.add_argument("--texture-scale", type=float, default=20.0, help="millimetres per repeat of the image (default 20)")
    parser.add_argument("--wireframe", action="store_true", help="start in wireframe")
    parser.add_argument("--snapshot", metavar="PNG", help="render one frame to this PNG and quit")
    parser.add_argument("--size", default="1100x800", help="window size, WIDTHxHEIGHT (default 1100x800)")
    args = parser.parse_args()

    mesh = args.mesh or default_mesh()
    if not mesh or not os.path.exists(mesh):
        print("No mesh to show. Build the model in HB first (it writes .cad-build\\main.stl), or give a file:  py view_opengl.py part.stl")
        return 1
    width, _, height = args.size.partition("x")
    try:
        Viewer(mesh, args.color, args.texture, args.texture_scale, args.snapshot, (int(width), int(height)), args.wireframe)
    except ValueError as error:
        print(f"{mesh}: {error}")
        return 1
    pyglet.app.run()
    return 0


if __name__ == "__main__":
    sys.exit(main())
