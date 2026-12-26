"""
Builds every 3D model for Goat Society from code. Run it with:
    blender -b --factory-startup -P Art/build_models.py -- <output folder> [preview folder]

Units are single meshes with no skeleton. Each vertex stores which body part it belongs to (UV2) and the game's
vertex shader swings the parts, so a thousand animated goats cost one draw call per unit type.
Vertex colour = base colour; alpha below 0.5 means "tint with the player's team colour".
UV1.x = roughness, UV1.y = metallic.
"""
import bpy, bmesh, json, math, os, random, sys
from mathutils import Vector, Matrix, Euler

argv = sys.argv[sys.argv.index("--") + 1:]
OUT = argv[0]; PREVIEW = argv[1] if len(argv) > 1 else None
os.makedirs(OUT, exist_ok=True)

PARTS = {"body": 0, "head": 1, "legFL": 2, "legFR": 3, "legBL": 4, "legBR": 5, "tail": 6, "weapon": 7, "wingL": 8, "wingR": 9, "jaw": 10, "spin": 11}
TEAM = "team"

def srgb(h):
    c = [int(h[i:i+2], 16) / 255 for i in (0, 2, 4)]
    return tuple(x / 12.92 if x <= .04045 else ((x + .055) / 1.055) ** 2.4 for x in c)

class Model:
    """Collects primitives into one mesh, tagging each vertex with colour, material and body part."""
    def __init__(s, name):
        s.name = name; s.bm = bmesh.new(); s.pivots = {}
        s.col = s.bm.loops.layers.float_color.new("Color"); s.uv = s.bm.loops.layers.uv.new("UVMap"); s.uv2 = s.bm.loops.layers.uv.new("UV2")
        s.part = "body"; s.rng = random.Random(name)
    def use(s, part, pivot=None):
        s.part = part
        if pivot: s.pivots[part] = pivot
        return s
    def _finish(s, geom, color, rough, metal, mtx, smooth, shade):
        verts = [g for g in geom if isinstance(g, bmesh.types.BMVert)]
        bmesh.ops.transform(s.bm, matrix=mtx, verts=verts)
        faces = {f for v in verts for f in v.link_faces}
        a = 0.0 if color == TEAM else 1.0
        rgb = (0.9, 0.9, 0.9) if color == TEAM else srgb(color)
        zs = [v.co.z for v in verts]; lo, hi = min(zs), max(zs)
        for f in faces:
            f.smooth = smooth; j = 1 + s.rng.uniform(-.045, .045)
            for l in f.loops:
                g = 1 - shade * (1 - (l.vert.co.z - lo) / max(hi - lo, 1e-4))     # darker underneath, reads as baked occlusion
                l[s.col] = (min(rgb[0]*g*j, 1), min(rgb[1]*g*j, 1), min(rgb[2]*g*j, 1), a)
                l[s.uv].uv = (rough, 1 - metal); l[s.uv2].uv = (PARTS[s.part] / 16.0, 1.0)
        return verts
    def _m(s, p, r, sc): return Matrix.LocRotScale(Vector(p), Euler([math.radians(a) for a in r]), Vector(sc))
    def ball(s, p, sc, color, r=(0,0,0), rough=.85, metal=0, seg=12, rings=8, smooth=True, shade=.3, lump=0):
        g = bmesh.ops.create_uvsphere(s.bm, u_segments=seg, v_segments=rings, radius=1)["verts"]
        if lump:
            for v in g: v.co *= 1 + s.rng.uniform(-lump, lump)
        return s._finish(g, color, rough, metal, s._m(p, r, sc), smooth, shade)
    def ico(s, p, sc, color, r=(0,0,0), sub=1, lump=.12, rough=.95, metal=0, smooth=False, shade=.35):
        g = bmesh.ops.create_icosphere(s.bm, subdivisions=sub, radius=1)["verts"]
        for v in g: v.co *= 1 + s.rng.uniform(-lump, lump)
        return s._finish(g, color, rough, metal, s._m(p, r, sc), smooth, shade)
    def box(s, p, sc, color, r=(0,0,0), rough=.85, metal=0, bevel=.0, taper=1, shade=.2):
        g = bmesh.ops.create_cube(s.bm, size=1)["verts"]
        if taper != 1:
            for v in g:
                if v.co.z > 0: v.co.x *= taper; v.co.y *= taper
        if bevel:
            m = min(sc); edges = list({e for v in g for e in v.link_edges})
            for v in g: v.co = Vector((v.co.x*sc[0], v.co.y*sc[1], v.co.z*sc[2]))
            res = bmesh.ops.bevel(s.bm, geom=edges, offset=bevel*m, segments=2, profile=.6, affect='EDGES')
            g = list({v for f in res["faces"] for v in f.verts} | {v for v in g if v.is_valid}); seen = set(g); stack = list(g)
            while stack:
                for e in stack.pop().link_edges:
                    for w in e.verts:
                        if w not in seen: seen.add(w); stack.append(w)
            return s._finish(list(seen), color, rough, metal, s._m(p, r, (1,1,1)), False, shade)
        return s._finish(g, color, rough, metal, s._m(p, r, sc), False, shade)
    def cone(s, p, r1, r2, h, color, r=(0,0,0), seg=10, rough=.85, metal=0, smooth=True, shade=.2, sc=(1,1,1)):
        g = bmesh.ops.create_cone(s.bm, cap_ends=True, segments=seg, radius1=r1, radius2=max(r2, .0005), depth=h)["verts"]
        v = s._finish(g, color, rough, metal, s._m(p, r, sc), smooth, shade)
        for f in {f for w in v for f in w.link_faces}:
            if len(f.verts) > 4: f.smooth = False
        return v
    def tube(s, pts, radii, color, seg=7, rough=.6, metal=0, shade=.1):
        """Tapered tube through points: horns, tails, handles."""
        rings = []; pts = [Vector(p) for p in pts]
        for i, p in enumerate(pts):
            d = (pts[min(i+1, len(pts)-1)] - pts[max(i-1, 0)]).normalized(); q = d.to_track_quat('Z', 'Y')
            rings.append([s.bm.verts.new(p + q @ Vector((math.cos(a)*radii[i], math.sin(a)*radii[i], 0))) for a in [k*2*math.pi/seg for k in range(seg)]])
        for a, b in zip(rings, rings[1:]):
            for k in range(seg): s.bm.faces.new((a[k], a[(k+1)%seg], b[(k+1)%seg], b[k]))
        s.bm.faces.new(rings[0][::-1]); s.bm.faces.new(rings[-1])
        return s._finish([v for r in rings for v in r], color, rough, metal, Matrix(), True, shade)
    def prism(s, p, w, d, h, color, over=0, rough=.9, r=(0,0,0), top=0, shade=.25):
        """Gabled roof: ridge runs along Y. top>0 gives a flat-topped ridge."""
        w += over; d += over; c = [(-w/2,-d/2,0),(w/2,-d/2,0),(w/2,d/2,0),(-w/2,d/2,0),(-top/2,-d/2,h),(top/2,-d/2,h),(top/2,d/2,h),(-top/2,d/2,h)]
        if top == 0: c = c[:4] + [(0,-d/2,h),(0,d/2,h)]; fs = [(3,2,1,0),(0,1,4),(2,3,5),(1,2,5,4),(3,0,4,5)]
        else: fs = [(3,2,1,0),(0,1,5,4),(2,3,7,6),(1,2,6,5),(3,0,4,7),(4,5,6,7)]
        v = [s.bm.verts.new(q) for q in c]
        for f in fs: s.bm.faces.new([v[i] for i in f])
        return s._finish(v, color, rough, 0, s._m(p, r, (1,1,1)), False, shade)
    def object(s):
        s.bm.normal_update(); me = bpy.data.meshes.new(s.name); s.bm.to_mesh(me); s.bm.free()
        me.color_attributes.active_color = me.color_attributes["Color"]
        me.color_attributes.render_color_index = me.color_attributes.active_color_index
        ob = bpy.data.objects.new(s.name, me); bpy.context.collection.objects.link(ob); me.materials.append(MAT); return ob

def make_mat():
    m = bpy.data.materials.new("Goat"); m.use_nodes = True; nt = m.node_tree; b = nt.nodes["Principled BSDF"]
    c = nt.nodes.new("ShaderNodeVertexColor"); c.layer_name = "Color"
    mix = nt.nodes.new("ShaderNodeMix"); mix.data_type = 'RGBA'; mix.inputs[7].default_value = (1,1,1,1); mix.inputs[6].default_value = (*srgb("3d7fe0"), 1)
    nt.links.new(c.outputs[1], mix.inputs[0]); nt.links.new(c.outputs[0], mix.inputs[7]); nt.links.new(mix.outputs[2], b.inputs["Base Color"]); b.inputs["Roughness"].default_value = .8
    return m

# --------------------------------------------------------------------------------------------- animals (facing +Y in Blender = -Z in Godot)
WOOD, DARKWOOD, STEEL, GOLD, LEATHER, STRAW, ROPE = "8a5a33", "5b3a22", "aab4c0", "e8b63a", "7a4a2a", "e0bf62", "c9a86a"
SPEC = {
    "goats":    dict(fur="e9e0d0", fur2="b99a78", skin="d9a48f", hoof="3b3029", l=.50, w=.25, h=.27, leg=.32, head=.17, neck=.20, legw=.055),
    "cows":     dict(fur="f3efe8", fur2="3a2b26", skin="e8a7a0", hoof="2b2422", l=.64, w=.36, h=.38, leg=.30, head=.22, neck=.12, legw=.085),
    "sheep":    dict(fur="f7f2e6", fur2="3f3835", skin="3f3835", hoof="2a2523", l=.46, w=.34, h=.34, leg=.22, head=.15, neck=.10, legw=.045),
    "pigs":     dict(fur="f0a3a0", fur2="d97f80", skin="f7bdb6", hoof="6a4040", l=.54, w=.31, h=.31, leg=.19, head=.21, neck=.05, legw=.065),
    "chickens": dict(fur="fbf4e4", fur2="c9782e", skin="d8322b", hoof="f0a020", l=.34, w=.26, h=.29, leg=.20, head=.15, neck=.18, legw=.025),
}

def eyes(m, c, r, spread, fwd, up):
    for sx in (-1, 1):
        m.ball((c[0]+sx*spread, c[1]+fwd, c[2]+up), (r, r*.75, r*1.1), "ffffff", rough=.25, seg=8, rings=6, shade=0)
        m.ball((c[0]+sx*(spread+r*.12), c[1]+fwd+r*.55, c[2]+up), (r*.5, r*.45, r*.62), "17120f", rough=.1, seg=6, rings=5, shade=0)

def horn(m, base, side, kind, k=1.0, color="6d5c4a"):
    x, y, z = base; s = side
    if kind == "goat": pts = [(0,0,0),(.02,-.05,.10),(.05,-.14,.15),(.08,-.22,.12)]; rad = [.038,.032,.022,.006]
    elif kind == "curl": pts = [(0,0,0),(.08,-.05,.05),(.14,-.12,0),(.15,-.10,-.09),(.14,0,-.11),(.16,.06,-.05)]; rad = [.055,.052,.045,.036,.024,.006]
    elif kind == "bull": pts = [(0,0,0),(.09,0,.01),(.15,.02,.07),(.15,.05,.14)]; rad = [.036,.032,.021,.005]
    else: pts = [(0,0,0),(.16,0,-.01),(.30,.02,.04),(.38,.06,.15)]; rad = [.045,.038,.026,.005]    # longhorn
    m.tube([(x+s*a*k, y+b*k, z+c*k) for a, b, c in pts], [r*k for r in rad], color, rough=.5)

def animal(m, tribe, bulk=1.0, armor=0, horns=None, fur=None, fur2=None):
    """The base creature. Returns anchor points that gear is attached to."""
    S = dict(SPEC[tribe]); fur = fur or S["fur"]; fur2 = fur2 or S["fur2"]
    L, W, H, G = S["l"]*bulk, S["w"]*bulk, S["h"]*bulk, S["leg"]*(1+(bulk-1)*.5); bz = G + H*.45; hd = S["head"]*(1+(bulk-1)*.6)
    m.use("body", (0, 0, bz))
    if tribe == "chickens":
        m.ball((0,0,bz), (W*.62,L*.60,H*.66), fur, r=(18,0,0)); m.ball((0,L*.26,bz+H*.1), (W*.48,L*.36,H*.55), fur)
        neck = (0, L*.38, bz+H*.38); hc = (0, L*.50, bz+H*.55+S["neck"]*bulk)
        m.tube([(0,L*.30,bz+H*.2),(0,L*.44,bz+H*.5),hc], [W*.44,W*.32,hd*.62], fur, seg=10, rough=.9)
        for i,(a,c) in enumerate(((-24,fur2),(0,fur2),(24,"7d3f1c"))): m.use("tail",(0,-L*.45,bz+H*.2)); m.ball((math.sin(math.radians(a))*.10,-L*.72,bz+H*.52), (.035*bulk,.07*bulk,.17*bulk), c, r=(38,a,0), seg=8)
        for part, sx in (("wingL",-1),("wingR",1)):
            m.use(part, (sx*W*.52, L*.12, bz+H*.25)); m.ball((sx*W*.62,-L*.06,bz+H*.05), (.05*bulk,L*.42,H*.40), fur2 if fur2 != "3a2b26" else fur, r=(14,0,sx*4), seg=10)
        for part, sx in (("legFL",-1),("legFR",1)):
            m.use(part, (sx*W*.3, 0, G)); m.cone((sx*W*.3,0,G*.55), S["legw"]*bulk, S["legw"]*bulk, G*1.0, S["hoof"], seg=6)
            for a in (-32, 0, 32): m.cone((sx*W*.3+math.sin(math.radians(a))*.05*bulk, .055*bulk, .018), .02*bulk, .006, .11*bulk, S["hoof"], r=(-90,0,-a), seg=5)
        m.use("head", neck); m.ball(hc, (hd*.72,hd*.76,hd*.74), fur)
        m.cone((0,hc[1]+hd*.95,hc[2]-.01), hd*.30, .004, hd*.62, S["hoof"], r=(-90,0,0), seg=8, rough=.5)
        for i in range(3): m.ball((0,hc[1]+hd*(.35-.36*i),hc[2]+hd*(.86-.10*abs(i-1))), (.022*bulk,hd*.24,hd*(.34 if i==1 else .26)), S["skin"], seg=8)
        m.ball((0,hc[1]+hd*.62,hc[2]-hd*.62), (.026*bulk,.03*bulk,hd*.32), S["skin"], seg=8); eyes(m, hc, hd*.19, hd*.50, hd*.44, hd*.2)
    else:
        if tribe == "sheep":
            r = random.Random(3)
            m.ball((0,0,bz), (W*.56,L*.54,H*.56), fur, shade=.35)
            for i in range(26):
                a = i*2.39996; z = 1-2*(i+.5)/26; q = math.sqrt(max(0,1-z*z))
                m.ball((math.cos(a)*q*W*.50, math.sin(a)*q*L*.52, bz+z*H*.50), [r.uniform(.085,.115)*bulk]*3, fur, seg=8, rings=6, rough=1, shade=.3)
        else:
            m.ball((0,0,bz), (W*.54,L*.56,H*.55), fur, seg=14, rings=10); m.ball((0,L*.27,bz+H*.03), (W*.52,L*.31,H*.56), fur); m.ball((0,-L*.28,bz), (W*.53,L*.30,H*.53), fur)
        if tribe == "cows":
            for x,y,z,a in ((.42,.10,.18,.13),(-.44,-.18,.12,.15),(.38,-.32,.22,.11),(-.30,.30,.36,.11),(.1,-.1,.50,.13)): m.ball((x*W,y*L,bz+z*H), (a*bulk*.62,a*bulk*1.05,a*bulk*.8), fur2, seg=9)
            m.ball((0,-L*.22,G*.86), (W*.24,L*.13,H*.17), S["skin"])
        if tribe == "goats": m.ball((0,-.02,bz-H*.30), (W*.40,L*.42,H*.30), fur2)
        for part,sx,sy in (("legFL",-1,1),("legFR",1,1),("legBL",-1,-1),("legBR",1,-1)):
            x, y = sx*W*.33, sy*L*.33; m.use(part, (x,y,G)); lw = S["legw"]*bulk
            m.cone((x,y,G*.60), lw*.85, lw*1.35, G*.95, fur if tribe != "sheep" else S["skin"], seg=8); m.cone((x,y,G*.09), lw*1.12, lw*.95, G*.18, S["hoof"], seg=8, rough=.5)
        m.use("tail", (0,-L*.52,bz+H*.25))
        if tribe == "cows": m.tube([(0,-L*.52,bz+H*.28),(0,-L*.66,bz+H*.1),(0,-L*.66,bz-H*.35)], [.022,.017,.013], fur); m.ball((0,-L*.66,bz-H*.45), (.035,.035,.07), fur2, seg=7)
        elif tribe == "pigs": m.tube([(0,-L*.54,bz+H*.18)]+[(math.cos(t*1.5)*.04,-L*.56-.022*t,bz+H*.2+math.sin(t*1.5)*.04) for t in range(1,7)], [.018]*6+[.007], fur2, seg=6)
        else: m.ball((0,-L*.58,bz+H*.26), (.045,.08,.055), fur if tribe=="sheep" else fur2, r=(35,0,0), seg=8)
        neck = (0, L*.42, bz+H*.22); up = S["neck"]*bulk; hc = (0, L*.50+hd*.55, bz+H*.30+up)
        if up > .08: m.use("head", neck); m.tube([(0,L*.36,bz+H*.05),(0,L*.47,bz+H*.30+up*.4),hc], [W*.40,W*.30,hd*.62], fur, seg=10, rough=.9)
        m.use("head", neck); face = S["skin"] if tribe == "sheep" else fur
        m.ball(hc, (hd*.72,hd*.86,hd*.76), face)
        if tribe == "goats":
            m.ball((0,hc[1]+hd*.72,hc[2]-hd*.26), (hd*.44,hd*.60,hd*.40), fur2, r=(-12,0,0)); m.ball((0,hc[1]+hd*1.24,hc[2]-hd*.26), (hd*.2,hd*.1,hd*.13), "5a4038", seg=8)
            m.cone((0,hc[1]+hd*.85,hc[2]-hd*1.02), .008, hd*.26, hd*.75, fur, r=(12,0,0), seg=7)
        elif tribe == "cows":
            m.ball((0,hc[1]+hd*.74,hc[2]-hd*.30), (hd*.60,hd*.50,hd*.46), S["skin"]); m.ball((0,hc[1]+hd*.10,hc[2]+hd*.55), (hd*.34,hd*.30,hd*.28), fur2, seg=9)
            for sx in (-1,1): m.ball((sx*hd*.25,hc[1]+hd*1.18,hc[2]-hd*.22), (hd*.09,hd*.06,hd*.11), "8c4a48", seg=6)
        elif tribe == "sheep":
            m.ball((0,hc[1]+hd*.62,hc[2]-hd*.24), (hd*.46,hd*.52,hd*.42), face)
            for i in range(7): a=i*math.pi*2/7; m.ball((math.cos(a)*hd*.42,hc[1]-hd*.18+math.sin(a)*hd*.34,hc[2]+hd*.66), [hd*.36]*3, fur, seg=7, rings=5, rough=1)
        else:
            m.cone((0,hc[1]+hd*.92,hc[2]-hd*.16), hd*.46, hd*.40, hd*.52, S["skin"], r=(-90,0,0), seg=12)
            for sx in (-1,1): m.ball((sx*hd*.16,hc[1]+hd*1.18,hc[2]-hd*.15), (hd*.075,hd*.04,hd*.12), "8c4550", seg=6)
        for sx in (-1,1):
            e = (sx*hd*.86, hc[1]-hd*.10, hc[2]+hd*(.30 if tribe != "pigs" else .62))
            if tribe == "pigs": m.cone(e, hd*.34, .01, hd*.62, fur2, r=(-28,sx*28,0), seg=5, sc=(1,.45,1))
            else: m.ball(e, (hd*.42,hd*.12,hd*.20), fur2 if tribe != "sheep" else face, r=(0,sx*22,sx*-14), seg=8)
        eyes(m, hc, hd*.20, hd*.44, hd*.58, hd*.24)
        hs = horns if horns is not None else {"goats":("goat",1),"cows":("bull",.8)}.get(tribe)
        if hs:
            for sx in (-1,1): horn(m, (sx*hd*.38,hc[1]-hd*.10,hc[2]+hd*.58), sx, *hs)
    # team-coloured cloth and armour
    m.use("body")
    if armor == 0: m.tube([(math.cos(a)*W*.60, L*.05+math.sin(t)*0, bz+math.sin(a)*H*.62) for t, a in enumerate([k*math.pi/10 for k in range(-1,12)])], [.022*bulk]*13, TEAM, seg=6, rough=.8)
    if armor >= 1:
        m.ball((0,-L*.02,bz+H*.10), (W*.60,L*.40,H*.56), TEAM, seg=14, rings=8, rough=.75)
        m.ball((0,-L*.02,bz+H*.19), (W*.50,L*.24,H*.53), LEATHER, seg=12, rings=8, rough=.6)
    if armor >= 2:
        m.ball((0,L*.30,bz+H*.09), (W*.60,L*.30,H*.60), STEEL, seg=12, rings=8, rough=.32, metal=.85)
        for sx in (-1,1): m.ball((sx*W*.52,L*.24,bz+H*.22), (.075*bulk,.12*bulk,.10*bulk), STEEL, seg=8, rough=.3, metal=.85); m.ball((sx*W*.545,-L*.12,bz-H*.02), (.02,.10*bulk,.10*bulk), GOLD, seg=8, rough=.3, metal=.8)
    return dict(L=L, W=W, H=H, G=G, bz=bz, hd=hd, hc=hc, neck=neck, back=bz+H*.55, tribe=tribe, k=bulk)

def helmet(m, A, kind="cap"):
    hc, hd = A["hc"], A["hd"]; m.use("head")
    m.ball((0,hc[1]-hd*.12,hc[2]+hd*.30), (hd*.80,hd*.80,hd*.62), STEEL, seg=12, rings=8, rough=.3, metal=.85)
    m.cone((0,hc[1]-hd*.10,hc[2]+hd*.16), hd*.90, hd*.84, hd*.14, GOLD, seg=14, rough=.35, metal=.8)
    if kind == "plume":
        for i in range(5): m.ball((0,hc[1]+hd*(.30-.28*i),hc[2]+hd*(1.12-.05*abs(i-1.5))), (hd*.10,hd*.24,hd*.36), TEAM, seg=7)
    if kind == "face": m.box((0,hc[1]+hd*.64,hc[2]+hd*.02), (hd*.20,hd*.12,hd*.9), STEEL, rough=.3, metal=.85, bevel=.2)

def pole(m, x, y0, y1, z, r=.018): m.cone((x,(y0+y1)/2,z), r, r, abs(y1-y0), WOOD, r=(-90,0,0), seg=7)
def spear(m, A):
    x, z, y = A["W"]*.72, A["bz"]+A["H"]*.12, A["L"]; k = A["k"]; m.use("weapon", (x,0,z)); pole(m, x, -y*.7, y*1.15, z, .02*k); m.cone((x,y*1.15+.09*k,z), .05*k, .003, .20*k, STEEL, r=(-90,0,0), seg=6, rough=.25, metal=.9, sc=(1,.5,1)); m.box((x,y*.95,z-.05*k), (.008,.16*k,.12*k), TEAM)
def shield(m, A, r=.17):
    x, k = -A["W"]*.70, A["k"]; m.use("body"); m.cone((x,A["L"]*.18,A["bz"]+.02), r*k, r*k, .035, TEAM, r=(0,90,0), seg=14); m.cone((x-.012,A["L"]*.18,A["bz"]+.02), r*k*1.1, r*k*1.1, .02, STEEL, r=(0,90,0), seg=14, rough=.3, metal=.85); m.cone((x-.022,A["L"]*.18,A["bz"]+.02), r*k*.92, r*k*.92, .02, TEAM, r=(0,90,0), seg=14); m.ball((x-.035,A["L"]*.18,A["bz"]+.02), [r*k*.26]*3, GOLD, seg=8, rough=.3, metal=.85)
def pickaxe(m, A):
    x, z, k = A["W"]*.66, A["bz"]+A["H"]*.45, A["k"]; m.use("weapon", (x,-A["L"]*.1,z)); m.cone((x,A["L"]*.28,z+.10), .016, .016, .44*k, WOOD, r=(-55,0,0), seg=6)
    m.tube([(x,A["L"]*.28+.12,z+.27),(x,A["L"]*.28+.18,z+.23),(x,A["L"]*.28+.26,z+.12)], [.012,.026,.006], STEEL, metal=.8, rough=.35); m.tube([(x,A["L"]*.28+.18,z+.23),(x,A["L"]*.28+.13,z+.32),(x,A["L"]*.28+.03,z+.36)], [.026,.022,.006], STEEL, metal=.8, rough=.35)
def basket(m, A):
    y, z, k = -A["L"]*.18, A["back"], A["k"]; m.use("body"); m.cone((0,y,z+.07*k), .10*k, .135*k, .17*k, "b98a4a", seg=12, smooth=False); m.cone((0,y,z+.155*k), .145*k, .145*k, .025, ROPE, seg=12)
def bow(m, A):
    k, hc = A["k"], A["hc"]; x, y, z = 0, A["L"]*.10, A["back"]+.17*k; m.use("weapon", (0,y,z)); m.cone((0,y-.10,z-.10), .035*k, .05*k, .18*k, LEATHER, seg=8)
    m.tube([(sx*.26*k,y+.03-abs(sx)*.13*k+.12,z) for sx in (-1,-.7,-.35,0,.35,.7,1)], [.008,.016,.02,.024,.02,.016,.008], WOOD, seg=6); m.tube([(-.26*k,y+.03-.01*k,z),(0,y-.10*k,z),(.26*k,y+.03-.01*k,z)], [.004]*3, "efe6d0", seg=4); m.cone((0,y+.04,z+.012), .008, .008, .36*k, WOOD, r=(-90,0,0), seg=5); m.cone((0,y+.24*k,z+.012), .022, .002, .06, STEEL, r=(-90,0,0), seg=5, metal=.8, rough=.3)
def sling(m, A, ball, r=.065):
    k = A["k"]; z = A["back"]; m.use("weapon", (0,-A["L"]*.15,z)); m.box((0,-A["L"]*.15,z+.05), (.22*k,.2*k,.08*k), WOOD, bevel=.2)
    for sx in (-1,1): m.cone((sx*.085*k,-A["L"]*.15,z+.16*k), .016, .014, .2*k, WOOD, r=(0,sx*12,0), seg=6)
    m.cone((0,-A["L"]*.15-.02,z+.24*k), .07*k, .10*k, .07*k, LEATHER, seg=10); m.ico((0,-A["L"]*.15-.02,z+.30*k), [r*k]*3, ball, sub=1, lump=.10)
    m.use("body"); 
    for i in range(3): m.ico((-A["W"]*.55,-A["L"]*.2+i*.09,A["bz"]+.05), [r*k*.7]*3, ball, sub=1)
def banner(m, A):
    m.use("body"); z = A["back"]; m.cone((-.05,-A["L"]*.34,z+.24), .012, .012, .56, WOOD, seg=6); m.box((-.05,-A["L"]*.34-.12,z+.42), (.012,.24,.17), TEAM)
def staff(m, A, orb="9be870"):
    x, k = A["W"]*.70, A["k"]; m.use("weapon", (x,0,A["bz"])); m.cone((x,A["L"]*.25,A["bz"]+.12*k), .018, .022, .80*k, DARKWOOD, seg=7)
    m.tube([(x,A["L"]*.25,A["bz"]+.50*k),(x-.07,A["L"]*.25,A["bz"]+.58*k),(x-.05,A["L"]*.25,A["bz"]+.68*k),(x+.04,A["L"]*.25,A["bz"]+.68*k)], [.02,.018,.014,.008], DARKWOOD, seg=6); m.ball((x-.005,A["L"]*.25,A["bz"]+.61*k), [.045*k]*3, orb, rough=.1, seg=10)
def wheel(m, x, y, r, w=.06):
    m.use("body"); m.cone((x,y,r), r, r, w, DARKWOOD, r=(0,90,0), seg=16, smooth=False); m.cone((x,y,r), r*.80, r*.80, w*1.2, WOOD, r=(0,90,0), seg=16, smooth=False); m.cone((x,y,r), r*.22, r*.22, w*1.7, STEEL, r=(0,90,0), seg=10, metal=.8, rough=.4)
    for i in range(4): m.box((x,y,r), (w*1.35,r*1.7,r*.13), DARKWOOD, r=(i*45,0,0))

def shift_all(m, dy, scale):
    bmesh.ops.transform(m.bm, matrix=Matrix.Translation((0,dy,0)) @ Matrix.Scale(scale,4), verts=m.bm.verts[:])
    m.pivots = {k:(v[0]*scale,v[1]*scale+dy,v[2]*scale) for k, v in m.pivots.items()}

def siege(m, tribe, ammo):
    A = animal(m, tribe, .85); shift_all(m, .52, .9)
    m.use("body"); m.box((0,-.28,.26), (.50,.92,.09), WOOD, bevel=.15); m.box((0,-.28,.33), (.38,.60,.05), DARKWOOD)
    for sx in (-1,1):
        for y in (.02,-.58): wheel(m, sx*.30, y, .19)
        m.cone((sx*.11,.20,.34), .015, .015, .52, ROPE, r=(-82,0,0), seg=5); m.box((sx*.19,-.20,.52), (.06,.09,.46), WOOD, r=(-14,0,0), bevel=.15); m.box((sx*.19,-.42,.48), (.05,.07,.42), DARKWOOD, r=(28,0,0))
        m.box((sx*.265,-.28,.30), (.02,.50,.12), TEAM)
    m.cone((0,-.24,.72), .035, .035, .50, STEEL, r=(0,90,0), seg=8, metal=.8, rough=.4)
    m.use("weapon", (0,-.24,.72)); m.box((0,-.50,.62), (.07,.80,.06), WOOD, r=(18,0,0), bevel=.2); m.cone((0,-.86,.55), .10, .15, .11, LEATHER, seg=12)
    ammo(m, (0,-.86,.64)); m.box((0,-.05,.76), (.20,.16,.18), STEEL, metal=.6, rough=.5, bevel=.15)

def unit(tribe, role):
    m = Model(f"{tribe}_{role}"); T = tribe
    if role == "worker": A = animal(m, T, .86); pickaxe(m, A); basket(m, A); m.use("head"); hc, hd = A["hc"], A["hd"]; m.cone((0,hc[1]-hd*.05,hc[2]+hd*.62), hd*1.25, hd*1.15, hd*.08, STRAW, seg=14); m.cone((0,hc[1]-hd*.05,hc[2]+hd*.86), hd*.66, hd*.52, hd*.46, STRAW, seg=12); m.cone((0,hc[1]-hd*.05,hc[2]+hd*.72), hd*.69, hd*.67, hd*.13, TEAM, seg=12)
    elif role == "melee": A = animal(m, T, 1.0, 1); spear(m, A); shield(m, A); helmet(m, A)
    elif role == "ranged":
        A = animal(m, T, .94, 1)
        if T == "goats": bow(m, A)
        else: sling(m, A, {"cows":"7d8f3a","sheep":"f4eee0","pigs":"5a3c26","chickens":"f6e9cf"}[T])
        hc, hd = A["hc"], A["hd"]; m.use("head"); m.ball((0,hc[1]-hd*.2,hc[2]+hd*.32), (hd*.82,hd*.80,hd*.60), TEAM, seg=12, rings=8); m.cone((0,hc[1]-hd*.85,hc[2]+hd*.55), hd*.34, .01, hd*.7, TEAM, r=(70,0,0), seg=8)
    elif role == "heavy":
        A = animal(m, T, 1.28 if T != "chickens" else 1.36, 2, {"goats":("curl",1.15),"cows":("long",1.15)}.get(T), fur={"goats":"8d7f74","cows":"8a4f2b","pigs":"8a6a5c","chickens":"a8431f"}.get(T), fur2={"goats":"5c5048","cows":"f0e6d8","pigs":"5e4640","chickens":"23404a"}.get(T))
        helmet(m, A, "plume"); banner(m, A); hc, hd = A["hc"], A["hd"]; m.use("head")
        if T == "pigs":
            for sx in (-1,1): m.tube([(sx*hd*.38,hc[1]+hd*.80,hc[2]-hd*.36),(sx*hd*.62,hc[1]+hd*1.02,hc[2]-hd*.20),(sx*hd*.60,hc[1]+hd*1.10,hc[2]+hd*.16)], [.032,.026,.005], "f5ecd6", rough=.35)
        if T == "sheep":
            for sx in (-1,1): horn(m, (sx*hd*.40,hc[1]-hd*.10,hc[2]+hd*.45), sx, "curl", .8)
        if T == "chickens":
            for part, sx in (("legFL",-1),("legFR",1)): m.use(part); m.cone((sx*A["W"]*.3,-.05,A["G"]*.42), .02, .002, .15, STEEL, r=(100,0,0), seg=6, metal=.9, rough=.25)
    elif role == "siege":
        if T == "sheep":
            A = animal(m, T, 1.42, 2, ("curl", 1.75)); hc, hd = A["hc"], A["hd"]; m.use("head"); m.ball((0,hc[1]+hd*.30,hc[2]+hd*.34), (hd*.86,hd*.80,hd*.62), STEEL, seg=12, rings=8, rough=.3, metal=.85); m.box((0,hc[1]+hd*1.10,hc[2]+hd*.30), (hd*1.3,hd*.35,hd*.8), STEEL, metal=.85, rough=.35, bevel=.25)
            for sx in (-1,0,1): m.cone((sx*hd*.42,hc[1]+hd*1.42,hc[2]+hd*.30), hd*.15, .004, hd*.4, GOLD, r=(-90,0,0), seg=6, metal=.8, rough=.3)
        else: siege(m, T, {"goats": lambda m,p: m.ico(p,(.11,)*3,"8b8f94",lump=.15), "cows": lambda m,p: [m.cone((p[0],p[1],p[2]+i*.05-.03), .12-.03*i, .10-.035*i, .06, "5c4326", seg=12) for i in range(3)], "pigs": lambda m,p: m.ico(p,(.13,.13,.10),"4c3420",lump=.2), "chickens": lambda m,p: m.ball(p,(.085,.085,.12),"f8ecd2",rough=.4)}[T])
    else:
        A = animal(m, T, .95, 0 if T != "pigs" else 1); hc, hd = A["hc"], A["hd"]; z = A["back"]
        if T == "goats":
            staff(m, A); m.use("body"); m.ball((0,-.03,A["bz"]+A["H"]*.09), (A["W"]*.63,A["L"]*.52,A["H"]*.58), "4f7a3c", seg=14); m.use("head")
            for i in range(8): a=i*math.pi/4; m.ball((math.cos(a)*hd*.72,hc[1]-hd*.1+math.sin(a)*hd*.7,hc[2]+hd*.52), (hd*.24,hd*.24,hd*.12), "6fae45" if i%2 else "f0d050", seg=7)
        if T == "cows":
            m.use("body")
            for sx in (-1,1): m.cone((sx*A["W"]*.66,-.02,A["bz"]+.05), .11, .10, .28, "d5dce2", seg=12, metal=.7, rough=.3); m.cone((sx*A["W"]*.66,-.02,A["bz"]+.22), .055, .06, .08, "d5dce2", seg=10, metal=.7, rough=.3); m.cone((sx*A["W"]*.66,-.02,A["bz"]+.03), .114, .112, .07, TEAM, seg=12)
            m.use("head"); m.ball((0,hc[1]-hd*.15,hc[2]+hd*.62), (hd*.6,hd*.55,hd*.30), "ffffff"); m.box((0,hc[1]+hd*.34,hc[2]+hd*.70), (hd*.14,hd*.05,hd*.36), "d8322b"); m.box((0,hc[1]+hd*.34,hc[2]+hd*.70), (hd*.36,hd*.05,hd*.14), "d8322b")
        if T == "sheep":
            banner(m, A); m.use("weapon", (0,A["neck"][1]+.05,A["bz"]+.02)); m.cone((0,A["neck"][1]+.12,A["bz"]-.05), .13, .055, .19, GOLD, seg=14, metal=.9, rough=.25); m.ball((0,A["neck"][1]+.12,A["bz"]-.15), [.035]*3, "7a5a18", seg=8); m.use("head"); horn(m, (-hd*.4,hc[1]-hd*.1,hc[2]+hd*.45), -1, "curl", .6); horn(m, (hd*.4,hc[1]-hd*.1,hc[2]+hd*.45), 1, "curl", .6)
        if T == "pigs":
            m.use("body")
            for sx in (-1,0,1): m.cone((sx*.13,-.06,z+.10-abs(sx)*.05), .085, .085, .34, "b5322a", r=(90,0,0), seg=12); m.cone((sx*.13,.10,z+.10-abs(sx)*.05), .088, .088, .03, DARKWOOD, r=(90,0,0), seg=12)
            m.use("tail"); m.tube([(0,-.22,z+.10),(0,-.32,z+.20),(.03,-.36,z+.30)], [.012]*3, ROPE, seg=5); m.ball((.03,-.36,z+.33), [.035]*3, "ffb030", seg=7, rough=.2, shade=0); m.use("head"); m.ball((0,hc[1]+hd*.52,hc[2]+hd*.28), (hd*.80,hd*.24,hd*.22), DARKWOOD, seg=10)
        if T == "chickens":
            m.use("head"); m.ball((0,hc[1]-hd*.15,hc[2]+hd*.30), (hd*.84,hd*.78,hd*.70), "ece4f4", seg=12); m.ball((0,hc[1]+hd*.42,hc[2]+hd*.52), (hd*.62,hd*.2,hd*.14), TEAM, seg=10); m.use("body"); m.cone((0,-.08,z+.05), .19, .24, .11, STRAW, seg=14, smooth=False)
            for a in range(3): m.ball((math.cos(a*2.1)*.09,-.08+math.sin(a*2.1)*.09,z+.13), (.06,.06,.08), "f8ecd2", rough=.4, seg=8)
    shift = {"cows":1.12,"chickens":.95,"sheep":1.02}.get(T, 1.05)
    shift_all(m, 0, shift)
    return m

# --------------------------------------------------------------------------------------------- buildings
STYLE = {
    "goats":    dict(wall="d9cdb8", trim="6b4a2e", roof="5d7487", base="8d8a84", shape="alpine"),
    "cows":     dict(wall="b23a2e", trim="f3ece0", roof="4b4744", base="8a7f74", shape="barn"),
    "sheep":    dict(wall="cfc7b4", trim="7d6a4e", roof="d9b75e", base="9b958a", shape="round"),
    "pigs":     dict(wall="b07850", trim="5c3b26", roof="8d5232", base="6e4c34", shape="mud"),
    "chickens": dict(wall="e8d6a8", trim="9a5f2c", roof="b9512f", base="a07c4c", shape="coop"),
}
def house(m, S, x, y, w, d, h, door=True, z0=0.0, roofh=None):
    """One hut in the tribe's architecture, door facing -Y (towards the camera)."""
    sh = S["shape"]; rh = roofh or w*.55
    if sh in ("round", "mud"):
        r = min(w, d)/2
        if sh == "round":
            m.cone((x,y,z0+h/2), r, r*.96, h, S["wall"], seg=18, smooth=False); m.cone((x,y,z0+.06), r*1.06, r*1.03, .12, S["base"], seg=18, smooth=False)
            for i in range(3): m.cone((x,y,z0+h+rh*(.14+.27*i)), r*(1.22-.34*i), r*(.92-.34*i), rh*.34, S["roof"], seg=18, smooth=False, shade=.45)
            m.ball((x,y,z0+h+rh*.98), [r*.13]*3, TEAM, seg=8)
        else:
            m.ball((x,y,z0+h*.42), (r*1.05,r*1.05,h*1.05), S["wall"], seg=16, rings=10, lump=.025, shade=.45); m.cone((x,y,z0+.05), r*1.2, r*1.06, .10, S["base"], seg=16)
            m.cone((x,y,z0+h*1.46), r*.42, r*.26, h*.22, S["roof"], seg=12); m.cone((x,y,z0+h*1.60), r*.30, r*.32, h*.08, TEAM, seg=12)
        fy = y - r*1.0
    else:
        lift = .16 if sh == "coop" else 0
        if lift:
            for sx in (-1,1):
                for sy in (-1,1): m.cone((x+sx*w*.40,y+sy*d*.40,z0+lift/2+.02), .035, .035, lift+.05, S["trim"], seg=6)
        z = z0+lift; m.box((x,y,z+h/2), (w,d,h), S["wall"]); 
        if not lift: m.box((x,y,z+.06), (w*1.05,d*1.05,.12), S["base"])
        for sx in (-1,1):
            for sy in (-1,1): m.box((x+sx*w*.49,y+sy*d*.49,z+h/2), (.07,.07,h), S["trim"])
        if sh == "barn":
            m.prism((x,y,z+h), w, d, rh*.62, S["roof"], over=.16, top=w*.60); m.prism((x,y,z+h+rh*.62), w*.60, d, rh*.38, S["roof"], over=.0); m.prism((x,y+.0,z+h-.02), w*.98, d*1.02, rh*.60, S["wall"], top=w*.56)
            for a in (-1,1): m.box((x,y-d/2-.012,z+h*.40), (.045,.02,h*.86), S["trim"], r=(0,a*38,0))
        elif sh == "coop":
            m.prism((x,y,z+h), w, d, rh*.75, S["roof"], over=.22)
            for i in range(5): m.box((x,y-d/2-.10-.07*i,z0+lift*(1-.2*i)+.01), (w*.24,.085,.03), S["trim"], r=(25,0,0))
        else:
            m.prism((x,y,z+h), w, d, rh*1.12, S["roof"], over=.24); m.prism((x,y,z+h-.02), w*.96, d*1.0, rh*.98, S["wall"])
            for sy in (-1,1):
                for sx in (-1,1): m.tube([(x+sx*.02,y+sy*(d/2+.10),z+h+rh*1.10),(x+sx*.13,y+sy*(d/2+.13),z+h+rh*1.26),(x+sx*.12,y+sy*(d/2+.14),z+h+rh*1.40)], [.026,.02,.006], "e9dfc8", seg=6)
        m.box((x,y,z+h+rh*(1.0 if sh=="barn" else .75 if sh=="coop" else 1.12)), (.07,d+.26,.05), TEAM); fy = y-d/2; z0 = z
    if door:
        m.box((x,fy-.01,z0+h*.30), (w*.24,.06,h*.60), S["trim"], bevel=.1); m.box((x,fy-.035,z0+h*.28), (w*.17,.05,h*.50), "2e2018")
    for sx in (-1,1):
        if w > .9 and sh not in ("round","mud"): m.box((x+sx*w*.31,fy-.008,z0+h*.58), (.17,.04,.17), S["trim"]); m.box((x+sx*w*.31,fy-.02,z0+h*.58), (.11,.04,.11), "ffd98a", rough=.2, shade=0)

def flag(m, x, y, z, h=.7, s=1.0): m.cone((x,y,z+h/2), .02*s, .016*s, h, DARKWOOD, seg=6); m.ball((x,y,z+h), [.03*s]*3, GOLD, seg=6, metal=.8, rough=.3); m.box((x+.17*s,y,z+h-.13*s), (.32*s,.015,.21*s), TEAM)
def logs(m, x, y, n=3):
    for r in range(n):
        for i in range(n-r): m.cone((x+(i-(n-r-1)/2)*.15,y,.075+r*.13), .072, .072, .62, "9a6a3c", r=(90,0,0), seg=9); m.cone((x+(i-(n-r-1)/2)*.15,y,.075+r*.13), .055, .055, .63, "e2bd85", r=(90,0,0), seg=9)
def crate(m, x, y, s=.24, r=10): m.box((x,y,s/2), (s,s,s), WOOD, r=(0,0,r), bevel=.08); m.box((x,y,s/2), (s*1.04,s*.18,s*1.04), DARKWOOD, r=(0,0,r))
def fence(m, x0, y0, x1, y1, c):
    n = max(1, int(math.hypot(x1-x0, y1-y0)/.32)); a = math.degrees(math.atan2(y1-y0, x1-x0)); l = math.hypot(x1-x0, y1-y0)
    for i in range(n+1): t=i/n; m.box((x0+(x1-x0)*t,y0+(y1-y0)*t,.15), (.05,.05,.30), c)
    for z in (.12,.23): m.box(((x0+x1)/2,(y0+y1)/2,z), (l,.025,.04), c, r=(0,0,a))
def mascot(m, T, x, y, z, s):
    """Tribe emblem on top of important buildings."""
    if T == "goats":
        for sx in (-1,1): horn(m, (x+sx*.07*s,y,z), sx, "goat", 2.4*s, "e9dfc8")
    elif T == "cows":
        for sx in (-1,1): horn(m, (x+sx*.05*s,y,z+.05), sx, "long", 1.5*s, "f3ecdc")
    elif T == "sheep": m.cone((x,y,z+.12*s), .20*s, .08*s, .28*s, GOLD, seg=14, metal=.9, rough=.25); m.ball((x,y,z-.03*s), [.05*s]*3, "7a5a18", seg=8)
    elif T == "pigs": m.cone((x,y-.05,z+.14*s), .17*s, .15*s, .14*s, "f7a8a8", r=(90,0,0), seg=14); [m.ball((x+sx*.06*s,y-.13*s,z+.14*s), (.028*s,.02,.045*s), "8c4550", seg=7) for sx in (-1,1)]
    else: m.ball((x,y,z+.16*s), (.14*s,.14*s,.20*s), "f8ecd2", rough=.35)

def building(T, kind):
    m = Model(f"{T}_{kind}"); S = STYLE[T]; tr = S["trim"]
    if kind == "hq":
        m.box((0,0,.06), (3.7,3.7,.12), S["base"], bevel=.3)
        house(m, S, 0, .35, 2.1, 1.9, 1.15, roofh=1.15); house(m, S, -1.22, -.55, .98, .98, .72, door=False, z0=.05); house(m, S, 1.22, -.55, .98, .98, .72, door=False, z0=.05)
        top = {"alpine":2.55,"barn":2.32,"round":2.30,"mud":1.95,"coop":2.25}[S["shape"]]; mascot(m, T, 0, .35-(1.0 if T in ("goats","cows") else 0), top-(.25 if T in ("goats","cows") else 0), 1.3); flag(m, -1.6, 1.5, .1, 1.7, 1.5); flag(m, 1.6, 1.5, .1, 1.7, 1.5)
        crate(m, 1.45, -1.45, .3); crate(m, 1.15, -1.55, .22, 30); logs(m, -1.35, -1.45, 3)
    elif kind == "house":
        house(m, S, -.28, .30, .98, .92, .52); fence(m, -.85,-.85,.85,-.85,tr); fence(m,.85,-.85,.85,.85,tr); fence(m,-.85,-.85,-.85,-.25,tr)
        for i in range(4): 
            for j in range(3): m.ico((.50+(i-1.5)*.02+.20*(j-1)*1.0, -.55+i*.32, .09), (.055,.055,.13), "e6b93c" if (i+j)%2 else "7fae3f", lump=.2)
        m.ball((-.48,-.55,.12), (.18,.22,.16), STRAW, lump=.05, seg=10)
    elif kind == "mill":
        house(m, S, .22, .32, .95, .95, .55, door=False); logs(m, -.55, .15, 3); m.use("spin", (.22,-.24,.62)); m.cone((.22,-.24,.62), .34, .34, .035, STEEL, r=(90,0,0), seg=18, smooth=False, metal=.8, rough=.35)
        for i in range(12): a=i*math.pi/6; m.cone((.22+math.cos(a)*.35,-.24,.62+math.sin(a)*.35), .04, .004, .09, STEEL, r=(0,90-math.degrees(a),0), seg=4, metal=.8, rough=.35)
        m.use("body"); m.box((.22,-.52,.30), (.9,.36,.07), WOOD); [m.box((.22+sx*.38,-.52,.15), (.07,.07,.30), tr) for sx in (-1,1)]; m.cone((.22,-.55,.41), .09, .09, .7, "9a6a3c", r=(0,90,0), seg=9)
    elif kind == "mine":
        for p, s in (((0,.42,.30),(.85,.52,.62)),((-.55,.30,.18),(.42,.42,.42)),((.58,.28,.2),(.40,.45,.45))): m.ico(p, s, "8b8780", sub=2, lump=.10)
        for x, z in ((-.35,.62),(.42,.52),(.05,.86)): m.ico((x,.12,z), (.10,.08,.09), "f2c12e", metal=.8, rough=.25)
        for sx in (-1,1): m.box((sx*.27,-.14,.30), (.10,.12,.62), tr)
        m.box((0,-.14,.64), (.78,.15,.11), tr); m.box((0,-.06,.29), (.44,.10,.54), "1d1510"); m.box((0,-.215,.65), (.40,.03,.10), TEAM)
        for sx in (-1,1): m.box((sx*.13,-.55,.03), (.035,.80,.04), STEEL, metal=.7, rough=.4)
        m.box((0,-.62,.20), (.36,.42,.22), tr, bevel=.1); m.ico((0,-.62,.32), (.17,.19,.10), "f2c12e", metal=.8, rough=.25)
        flag(m, -.72, -.55, 0, .75)
    elif kind == "barracks":
        house(m, S, -.35, .55, 1.75, 1.30, .85, roofh=.85); fence(m, -1.35,-1.35,-.45,-1.35,tr); fence(m, .45,-1.35,1.35,-1.35,tr); fence(m, 1.35,-1.35,1.35,1.2,tr)
        for y in (-.55,.35): m.cone((1.0,y,.38), .06, .06, .76, WOOD, seg=8); m.ball((1.0,y,.52), (.15,.13,.22), STRAW, seg=9, lump=.05); m.ball((1.0,y,.82), [.11]*3, STRAW, seg=8); m.cone((1.0,y,.55), .02, .02, .55, WOOD, r=(0,90,0), seg=6)
        m.box((-1.0,-.95,.22), (.62,.10,.05), WOOD); [m.cone((-1.24+i*.16,-.92,.38), .014, .014, .74, WOOD, r=(8,0,0), seg=5) for i in range(4)]; [m.cone((-1.24+i*.16,-.97,.78), .034, .003, .12, STEEL, r=(8,0,0), seg=5, metal=.8, rough=.3) for i in range(4)]
        flag(m, -1.3, -.2, 0, 1.5, 1.2); m.cone((-.35,-.14,.98), .20, .20, .05, TEAM, r=(90,0,0), seg=14); m.cone((-.35,-.175,.98), .07, .07, .05, GOLD, r=(90,0,0), seg=10, metal=.8, rough=.3)
    elif kind == "range":
        house(m, S, -.62, .62, 1.15, 1.15, .75, roofh=.7)
        for x, y in ((.55,1.05),(1.10,.90)):
            for sx in (-1,1): m.box((x+sx*.15,y,.28), (.045,.05,.60), WOOD, r=(0,sx*10,0))
            for r, c, o in ((.30,"f2ead8",0),(.215,"d2382e",.02),(.13,"f2ead8",.04),(.06,"e8b63a",.06)): m.cone((x,y-.08-o,.56), r, r, .05, c, r=(90,0,0), seg=16)
            m.cone((x+.07,y-.32,.60), .01, .01, .30, WOOD, r=(90,0,0), seg=5); m.box((x+.07,y-.45,.60), (.05,.08,.008), TEAM)
        fence(m, -1.35,-1.35,1.35,-1.35,tr); fence(m, 1.35,-1.35,1.35,.4,tr); m.box((-.9,-.75,.13), (.55,.36,.26), WOOD, bevel=.08); [m.cone((-1.05+i*.075,-.75,.36), .009, .009, .36, WOOD, r=(6,8*(i-2),0), seg=5) for i in range(5)]; m.ball((.45,-.70,.17), (.32,.24,.20), STRAW, seg=10, lump=.05); flag(m, .15, -.25, 0, 1.3, 1.1)
    elif kind == "academy":
        m.box((0,0,.08), (2.7,2.7,.16), S["base"], bevel=.3); m.box((0,-1.30,.05), (1.0,.3,.10), S["base"]); m.cone((0,.15,.72), .95, .90, 1.15, S["wall"], seg=8, smooth=False)
        for i in range(8): a=math.pi/8+i*math.pi/4; m.cone((math.cos(a)*1.15,.15+math.sin(a)*1.15,.68), .08, .07, 1.05, "f1ead9", seg=8)
        m.cone((0,.15,1.30), 1.32, 1.28, .14, tr, seg=16, smooth=False); m.ball((0,.15,1.36), (1.02,1.02,.72), S["roof"], seg=18, rings=10); m.cone((0,.15,1.42), 1.04, 1.02, .08, TEAM, seg=18); mascot(m, T, 0, .15, 2.05, 1.1); m.box((0,-.78,.52), (.40,.10,.72), "2e2018")
        m.box((-.98,-1.0,.30), (.30,.22,.30), tr, bevel=.1); m.box((-.98,-1.02,.48), (.34,.26,.05), "f6efdd", r=(18,0,0)); m.ball((1.0,-1.0,.44), [.17]*3, "4b8fd0", seg=12, rough=.3); m.cone((1.0,-1.0,.17), .13, .04, .20, GOLD, seg=10, metal=.8, rough=.3)
    elif kind == "tower":
        if S["shape"] in ("round","mud","alpine"): m.cone((0,0,.95), .62, .46, 1.9, S["wall"] if T != "goats" else S["base"], seg=12, smooth=False, shade=.4); m.cone((0,0,.10), .74, .66, .20, S["base"], seg=12, smooth=False)
        else:
            for sx in (-1,1):
                for sy in (-1,1): m.box((sx*.42,sy*.42,.95), (.13,.13,1.95), tr, r=(sy*4,-sx*4,0))
            m.box((0,0,.62), (.78,.78,.70), S["wall"]); [m.box((0,sy*.46,1.25), (.05,.04,1.05), tr, r=(0,40*sy,0)) for sy in (-1,1)]
        m.cone((0,0,1.95), .62, .74, .16, tr, seg=12, smooth=False)
        for i in range(8): a=i*math.pi/4; m.box((math.cos(a)*.66,math.sin(a)*.66,2.13), (.15,.24,.24), S["wall"], r=(0,0,math.degrees(a)))
        for i in range(4): a=math.pi/4+i*math.pi/2; m.box((math.cos(a)*.50,math.sin(a)*.50,2.42), (.06,.06,.80), tr)
        m.cone((0,0,3.02), .90, .03, .62, S["roof"], seg=8, smooth=False); m.cone((0,0,2.76), .92, .90, .06, TEAM, seg=8, smooth=False); mascot(m, T, 0, 0, 3.22, .6)
    elif kind == "wall":
        if T in ("goats","sheep","pigs"):
            r = random.Random(5); [m.ico(((i%2-.5)*.46,((i//2)%2-.5)*.46,.16+(i//4)*.28), (.29,.29,.19), S["base"] if T != "pigs" else S["wall"], sub=1, lump=.10) for i in range(12)]; m.box((0,0,.86), (.98,.98,.13), tr, bevel=.2)
        else: m.box((0,0,.40), (.98,.60,.80), S["wall"]); [m.cone((-.37+i*.25,0,.55), .12, .12, 1.0, tr, seg=8) for i in range(4)]; [m.cone((-.37+i*.25,0,1.14), .12, .01, .18, tr, seg=8) for i in range(4)]; m.box((0,0,.55), (1.0,.66,.10), S["trim"])
        m.box((0,0,.95), (.30,.30,.06), TEAM)
    elif kind == "gate":
        for sx in (-1,1): m.box((sx*.42,0,.62), (.18,.60,1.24), S["base"], bevel=.12); m.box((sx*.42,0,1.29), (.22,.66,.10), tr)
        m.box((0,0,1.16), (.84,.34,.20), tr, bevel=.1); m.box((0,-.19,1.16), (.44,.03,.16), TEAM); m.box((0,.19,1.16), (.44,.03,.16), TEAM); [m.box((sx*.30,.22*sx,.48), (.06,.44,.86), WOOD) for sx in (-1,1)]
    return m

# --------------------------------------------------------------------------------------------- scenery
def props():
    out = []
    for i, (c1, c2) in enumerate((("4d8b3c","6aa548"),("3f7d44","5b9a4e"),("5c9440","83b24c"))):
        m = Model(f"tree_{i}"); r = random.Random(i+1); m.use("body",(0,0,0)); m.tube([(0,0,-.05),(.02,.01,.35),(.0,.03,.75)], [.11,.075,.05], "6e4a2f", seg=7); m.use("head",(0,0,.45))
        for k in range(5): a=k*2.4; m.ico((math.cos(a)*.20*(k>0),math.sin(a)*.20*(k>0),.92+(.26 if k==0 else r.uniform(-.12,.12))), [r.uniform(.30,.38)]*3, c1 if k%2 else c2, sub=2, lump=.07, shade=.5)
        out.append(m)
    for i, c in enumerate(("2f6b46","3a7a4c")):
        m = Model(f"tree_{i+3}"); m.use("body",(0,0,0)); m.cone((0,0,.2), .08, .06, .45, "5e4029", seg=7); m.use("head",(0,0,.3))
        for k in range(4): m.cone((0,0,.50+k*.27), .46-.10*k, .05, .46, c, seg=9, smooth=False, shade=.5)
        out.append(m)
    for i in range(2):
        m = Model(f"gold_{i}"); r = random.Random(i+9); m.ico((0,0,.10), (.46,.44,.28), "8f887c", sub=2, lump=.12)
        for k in range(6): a=k*1.05+i; q=r.uniform(.12,.32); m.ico((math.cos(a)*q,math.sin(a)*q,.30-q*.3), (r.uniform(.09,.14),r.uniform(.09,.14),r.uniform(.12,.22)), "f5c430", sub=1, lump=.2, metal=.85, rough=.22, shade=.15)
        out.append(m)
    for i in range(3):
        m = Model(f"rock_{i}"); r = random.Random(i+20); m.ico((0,0,.18), (.52,.48,r.uniform(.42,.68)), "9a978f", sub=2, lump=.13, shade=.45); m.ico((.28,.18,.08), (.24,.22,.22), "86837b", sub=1); m.ball((-.05,0,.18+.44), (.24,.22,.08), "7f9a55", seg=8, lump=.1); out.append(m)
    m = Model("grass"); r = random.Random(4)
    for k in range(9): a=r.uniform(0,6.28); q=r.uniform(0,.16); x,y=math.cos(a)*q,math.sin(a)*q; h=r.uniform(.12,.24); m.tube([(x,y,0),(x+math.cos(a)*.03,y+math.sin(a)*.03,h*.6),(x+math.cos(a)*.08,y+math.sin(a)*.08,h)], [.014,.010,.002], "86b84e" if k%3 else "a5c95f", seg=3, shade=.55)
    out.append(m)
    for i, c in enumerate(("f6f0e2","f3c33c","c86fc0")):
        m = Model(f"flower_{i}"); r = random.Random(i)
        for k in range(4): x,y=r.uniform(-.2,.2),r.uniform(-.2,.2); m.cone((x,y,.07), .008, .006, .14, "6a9a42", seg=4); m.ico((x,y,.155), (.038,.038,.022), c, sub=1, lump=.1, shade=0)
        out.append(m)
    m = Model("camp"); m.cone((0,0,.50), .72, .04, 1.0, "a98a62", seg=7, smooth=False); m.cone((0,-.55,.28), .22, .02, .55, "2c1f16", seg=4, r=(-14,0,0)); [m.cone((math.cos(a)*.08,math.sin(a)*.08,1.0), .018, .018, .45, WOOD, r=(math.sin(a)*14,-math.cos(a)*14,0), seg=5) for a in (0,2.1,4.2)]
    for a in range(5): m.cone((1.25+math.cos(a*1.25)*.12,-.5+math.sin(a*1.25)*.12,.06), .04, .03, .34, DARKWOOD, r=(80,0,math.degrees(a*1.25)), seg=6)
    m.cone((-1.1,-.7,.8), .035, .03, 1.6, DARKWOOD, seg=7); m.box((-.82,-.7,1.35), (.55,.02,.36), TEAM); out.append(m)
    m = Model("hill"); m.cone((0,0,.10), 1.6, 1.45, .20, "a49c8c", seg=20, smooth=False); m.cone((0,0,.27), 1.15, 1.05, .16, "b5ad9c", seg=20, smooth=False); m.cone((0,0,.75), .42, .30, .85, "a49c8c", seg=8, smooth=False)
    m.cone((0,0,1.22), .50, .42, .14, GOLD, seg=8, metal=.85, rough=.3, smooth=False); m.ball((0,0,1.62), (.24,.30,.24), GOLD, metal=.85, rough=.25); m.ball((0,.28,1.86), (.13,.18,.14), GOLD, metal=.85, rough=.25); [horn(m, (sx*.06,.24,1.96), sx, "goat", 1.3, GOLD) for sx in (-1,1)]
    for i in range(8): a=i*math.pi/4; m.box((math.cos(a)*1.36,math.sin(a)*1.36,.34), (.12,.12,.34), "8d8678")
    m.box((0,-.36,.80), (.34,.05,.5), TEAM); out.append(m)
    for n, c, s in (("shot_arrow",None,0),("shot_rock","8b8f94",.13),("shot_cud","7d8f3a",.09),("shot_wool","f4eee0",.09),("shot_mud","5a3c26",.10),("shot_egg","f8ecd2",.08)):
        m = Model(n)
        if c is None: m.cone((0,0,0), .012, .012, .5, WOOD, r=(-90,0,0), seg=5); m.cone((0,.28,0), .032, .002, .09, STEEL, r=(-90,0,0), seg=5, metal=.8, rough=.3); [m.box((0,-.21,0), (.09,.11,.006), TEAM, r=(0,a,0)) for a in (0,90)]
        elif n == "shot_egg": m.ball((0,0,0), (s*.8,s*1.1,s*.8), c, rough=.4, seg=10)
        else: m.ico((0,0,0), (s,s,s), c, sub=1, lump=.12)
        out.append(m)
    return out

# --------------------------------------------------------------------------------------------- export
bpy.ops.wm.read_factory_settings(use_empty=True); MAT = make_mat(); pivots = {}; made = []
TR = list(SPEC); ROLES = ["worker","melee","ranged","heavy","siege","special"]; KINDS = ["hq","house","mill","mine","barracks","range","academy","tower","wall","gate"]
only = os.environ.get("ONLY", "")
models = [unit(t, r) for t in TR for r in ROLES] + [building(t, k) for t in TR for k in KINDS] + props()
for m in models:
    if only and only not in m.name: m.bm.free(); continue
    # Blender is Z-up facing +Y; Godot is Y-up facing -Z. The exporter converts vertices, so convert pivots the same way.
    pivots[m.name] = {k: [round(v[0],4), round(v[2],4), round(-v[1],4)] for k, v in m.pivots.items()}
    name = m.name; ob = m.object(); made.append(ob)
    bpy.ops.object.select_all(action='DESELECT'); ob.select_set(True); bpy.context.view_layer.objects.active = ob
    bpy.ops.export_scene.gltf(filepath=os.path.join(OUT, name + ".glb"), use_selection=True, export_yup=True, export_apply=False, export_animations=False, export_vertex_color='ACTIVE', export_all_vertex_colors=False, export_materials='EXPORT')
json.dump(pivots, open(os.path.join(OUT, "pivots.json"), "w"))
print("MODELS", len(made), "TRIS", sum(len(o.data.polygons) for o in made))

if PREVIEW:
    os.makedirs(PREVIEW, exist_ok=True); sc = bpy.context.scene
    sc.render.engine = 'BLENDER_EEVEE_NEXT' if 'BLENDER_EEVEE_NEXT' in [e.identifier for e in type(sc.render).bl_rna.properties['engine'].enum_items] else 'BLENDER_EEVEE'
    w = bpy.data.worlds.new("w"); sc.world = w; w.use_nodes = True; w.node_tree.nodes["Background"].inputs[0].default_value = (.55,.70,.85,1); w.node_tree.nodes["Background"].inputs[1].default_value = .8
    sun = bpy.data.objects.new("sun", bpy.data.lights.new("sun", 'SUN')); sun.data.energy = 3.5; sun.rotation_euler = (.7,.25,.9); sc.collection.objects.link(sun)
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam")); cam.data.type = 'ORTHO'; sc.collection.objects.link(cam); sc.camera = cam
    bpy.ops.mesh.primitive_plane_add(size=200); g = bpy.context.object; gm = bpy.data.materials.new("g"); gm.use_nodes = True; gm.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = (*srgb("7fa650"),1); g.data.materials.append(gm)
    for o in made: o.hide_render = True
    byname = {o.name: o for o in made}
    def sheet(file, rows, dx, dy, scale, res):
        show = []
        for j, row in enumerate(rows):
            for i, n in enumerate(row):
                if n not in byname: continue
                o = byname[n]; o.location = (i*dx, -j*dy, 0); o.rotation_euler = (0,0,math.radians(150 if 'units' in file else 0)); o.hide_render = False; show.append(o)
        cx, cy = (max(len(r) for r in rows)-1)*dx/2, -(len(rows)-1)*dy/2; el = math.radians(38)
        cam.location = (cx, cy-40*math.cos(el), 40*math.sin(el)+.4); cam.rotation_euler = (math.pi/2-el, 0, 0); cam.data.ortho_scale = scale; sc.render.resolution_x, sc.render.resolution_y = res; sc.render.filepath = os.path.join(PREVIEW, file); bpy.ops.render.render(write_still=True)
        for o in show: o.hide_render = True
    sheet("units.png", [[f"{t}_{r}" for r in ROLES] for t in TR], 1.75, 2.1, 10.8, (1500, 1150))
    sheet("buildings.png", [[f"{t}_{k}" for k in KINDS[:8]] for t in TR], 4.0, 4.6, 33, (1800, 1150))
    sheet("props.png", [["tree_0","tree_1","tree_2","tree_3","tree_4","gold_0","gold_1","rock_0"],["rock_1","rock_2","grass","flower_0","flower_1","camp","hill","shot_arrow"],[f"{t}_wall" for t in TR]+[f"{t}_gate" for t in TR[:3]]], 2.6, 2.8, 22, (1500, 800))
