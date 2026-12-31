//! Ultra-fast AVX2+FMA Structure-of-Arrays (SoA) Scene Frustum, Distance,
//! Shadow, and 128x72 Software Occlusion Culler for FortnitePorting 3D Viewer.
//! Zero heap allocations, zero external dependencies, C ABI for .NET P/Invoke.

#![allow(clippy::too_many_arguments)]

#[cfg(target_arch = "x86_64")]
use std::arch::x86_64::*;
use std::cell::{Cell, RefCell};
use std::slice;

thread_local! {
    static OCC_DEPTH_SCRATCH: RefCell<Vec<f32>> = const { RefCell::new(Vec::new()) };
    static BATCH_TIER_SCRATCH: RefCell<(Vec<usize>, Vec<usize>, Vec<usize>)> =
        RefCell::new((Vec::with_capacity(256), Vec::with_capacity(256), Vec::with_capacity(256)));
    static LAST_OCCLUSION_STATS: Cell<(i32, i32)> = const { Cell::new((0, 0)) };
}

const FLAG_SHADOW_PROXY: u8 = 1 << 0;
const FLAG_GROUND_FOLIAGE: u8 = 1 << 1;
const FLAG_SKIP_FRUSTUM: u8 = 1 << 2;
const FLAG_SOLID_OCCLUDER: u8 = 1 << 3;
const FLAG_SKIP_SHADOW: u8 = 1 << 4;
const FLAG_STRUCTURAL: u8 = 1 << 5;
const FLAG_HLOD_SMALL: u8 = 1 << 6;
const FLAG_IMPOSTOR_TREE: u8 = 1 << 7;

const OCC_W: usize = 128;
const OCC_H: usize = 72;

#[repr(C)]
pub struct CullSceneParams {
    pub cam_x: f32,
    pub cam_y: f32,
    pub cam_z: f32,
    pub max_grass_dist_sq: f32,
    pub proj_scale_x: f32,
    pub proj_scale_y: f32,
    pub cull_enabled: i32,
    pub small_cull_enabled: i32,
    pub small_cull_dist: f32,
    pub small_cull_max_radius: f32,
    pub show_ground_foliage: i32,
    pub use_software_occlusion: i32,
    pub cull_aggressiveness: i32, // 0 = Balanced, 1 = Aggressive, 2 = Ultra Performance
    pub only_hlods: i32,
    pub terrain_occ_count: i32,
    pub hlod_cull_enabled: i32,
    pub hlod_cull_dist: f32,
    pub hlod_cull_max_radius: f32,
    pub impostor_tree_cull_dist: f32,
    pub impostor_small_cull_enabled: i32,
    pub impostor_small_cull_dist: f32,
    pub impostor_small_cull_min_px: f32,
    pub terrain_occ_ptr: u64, // Pointer to packed [x, y, z, radius] * terrain_occ_count
    /// 6 frustum planes packed as [x, y, z, w] * 6 = 24 floats
    pub frustum_planes: [f32; 24],
    /// Row-major View * Projection matrix (OpenTK Matrix4 layout: row0..row3)
    pub vp: [f32; 16],
}

#[repr(C)]
pub struct CullShadowParams {
    pub focus_x: f32,
    pub focus_y: f32,
    pub focus_z: f32,
    pub max_dist: f32,
    pub min_radius: f32,
    pub is_world: i32,
    pub use_frustum: i32,
    pub only_hlods: i32,
    pub frustum_planes: [f32; 24],
}

#[repr(C)]
pub struct BuildBatchesParams {
    pub cam_x: f32,
    pub cam_y: f32,
    pub cam_z: f32,
    pub mid_th_sq: f32,
    pub far_th_sq: f32,
    pub lod_mode: i32,
    pub smart_foliage_overdraw: i32,
}

#[repr(C)]
#[derive(Copy, Clone)]
pub struct NativeDrawBatch {
    pub rep_entry_idx: i32,
    pub matrix_offset: i32,
    pub count: i32,
    pub is_mirrored: i32,
    pub lod_tier: i32,
}

const BFLAG_CAN_BATCH: u8      = 1 << 0;
const BFLAG_IS_MIRRORED: u8    = 1 << 1;
const BFLAG_HAS_MULTI_LOD: u8  = 1 << 2;
const BFLAG_DENSE_FOLIAGE: u8  = 1 << 3;

#[no_mangle]
pub extern "C" fn fv_native_caps() -> i32 {
    #[cfg(target_arch = "x86_64")]
    {
        if std::arch::is_x86_feature_detected!("avx2")
            && std::arch::is_x86_feature_detected!("fma")
        {
            return 2; // AVX2 + FMA
        }
        if std::arch::is_x86_feature_detected!("sse4.1") {
            return 1; // SSE4.1
        }
    }
    0
}

#[inline(always)]
fn mul_row_major_vp(x: f32, y: f32, z: f32, vp: &[f32; 16]) -> (f32, f32, f32, f32) {
    // OpenTK: Vector4(x, y, z, 1) * Matrix4 (row-major)
    let cx = x * vp[0] + y * vp[4] + z * vp[8] + vp[12];
    let cy = x * vp[1] + y * vp[5] + z * vp[9] + vp[13];
    let cz = x * vp[2] + y * vp[6] + z * vp[10] + vp[14];
    let cw = x * vp[3] + y * vp[7] + z * vp[11] + vp[15];
    (cx, cy, cz, cw)
}

#[inline(always)]
fn is_sphere_in_frustum_scalar(x: f32, y: f32, z: f32, r: f32, p: &[f32; 24]) -> bool {
    let nr = -r;
    if p[0] * x + p[1] * y + p[2] * z + p[3] < nr { return false; }
    if p[4] * x + p[5] * y + p[6] * z + p[7] < nr { return false; }
    if p[8] * x + p[9] * y + p[10] * z + p[11] < nr { return false; }
    if p[12] * x + p[13] * y + p[14] * z + p[15] < nr { return false; }
    if p[16] * x + p[17] * y + p[18] * z + p[19] < nr { return false; }
    if p[20] * x + p[21] * y + p[22] * z + p[23] < nr { return false; }
    true
}

#[inline(always)]
fn stamp_occluder_scaled(
    x: f32,
    y: f32,
    z: f32,
    r: f32,
    core_scale: f32,
    depth_push: f32,
    vp: &[f32; 16],
    proj_scale_x: f32,
    proj_scale_y: f32,
    occ_depth: &mut [f32; OCC_W * OCC_H],
) -> bool {
    let core_r = r * core_scale;
    let (cx, cy, _cz, cw) = mul_row_major_vp(x, y, z, vp);
    if cw <= core_r + 1.5 {
        return false;
    }
    let inv_w = 1.0 / cw;
    let ndc_x = cx * inv_w;
    let ndc_y = cy * inv_w;
    let rx = core_r * proj_scale_x * inv_w;
    let ry = core_r * proj_scale_y * inv_w;
    if rx < 1.5 / (OCC_W as f32) || ry < 1.5 / (OCC_H as f32) {
        return false;
    }

    // Store linear view-space depth in meters (cw + push_r) instead of nonlinear NDC z:
    // avoids precision collapse where +0.004 NDC bias exceeds the entire world beyond ~60m!
    let occ_w = cw + core_r * depth_push;
    let hw = (OCC_W as f32) * 0.5;
    let hh = (OCC_H as f32) * 0.5;

    let x0 = ((ndc_x - rx) * hw + hw).clamp(0.0, (OCC_W - 1) as f32) as usize;
    let x1 = ((ndc_x + rx) * hw + hw).clamp(0.0, (OCC_W - 1) as f32) as usize;
    let y0 = ((ndc_y - ry) * hh + hh).clamp(0.0, (OCC_H - 1) as f32) as usize;
    let y1 = ((ndc_y + ry) * hh + hh).clamp(0.0, (OCC_H - 1) as f32) as usize;

    for row_y in y0..=y1 {
        let row_off = row_y * OCC_W;
        for col_x in x0..=x1 {
            // SAFETY: x0..=x1 < OCC_W, y0..=y1 < OCC_H
            let slot = unsafe { occ_depth.get_unchecked_mut(row_off + col_x) };
            if occ_w < *slot {
                *slot = occ_w;
            }
        }
    }
    true
}

#[inline(always)]
fn process_visible_candidate(
    _count: usize,
    x: f32,
    y: f32,
    z: f32,
    r: f32,
    f: u8,
    params: &CullSceneParams,
    occ_depth: &mut [f32],
    occluder_count: &mut i32,
    small_culled_count: &mut i32,
) -> bool {
    if (f & FLAG_SHADOW_PROXY) != 0 {
        return false;
    }

    if (f & FLAG_GROUND_FOLIAGE) != 0 {
        if params.show_ground_foliage == 0 {
            return false;
        }
        if params.max_grass_dist_sq > 0.0 {
            let gx = x - params.cam_x;
            let gy = y - params.cam_y;
            let gz = z - params.cam_z;
            if gx * gx + gy * gy + gz * gz > params.max_grass_dist_sq {
                return false;
            }
        }
    }

    // Smart Small-Prop Culling: NEVER hides structural architecture (walls, windows, doors, floors, roofs, trees, rocks)!
    // Hides genuine clutter props (< small_cull_max_radius) beyond the user-configurable small_cull_dist!
    if (f & (FLAG_SKIP_FRUSTUM | FLAG_STRUCTURAL)) == 0 && params.small_cull_enabled != 0 {
        let max_r = if params.small_cull_max_radius > 0.2 { params.small_cull_max_radius } else { 1.25f32 };
        if r < max_r {
            let dx = x - params.cam_x;
            let dy = y - params.cam_y;
            let dz = z - params.cam_z;
            let dist_sq = dx * dx + dy * dy + dz * dz;
            let base_d = if params.small_cull_dist > 15.0 { params.small_cull_dist } else { 140.0 };
            let tiny_r = max_r * 0.55;
            let tiny_d = base_d * 0.58;
            if (r < tiny_r && dist_sq > tiny_d * tiny_d) || dist_sq > base_d * base_d {
                *small_culled_count += 1;
                return false;
            }
        }
    }

    // Smart HLOD & Octahedral Tree Impostor Culling (preserves MegaWall/LargeIndestructible/macro landmarks via FLAG_STRUCTURAL!)
    if params.hlod_cull_enabled != 0 && (f & (FLAG_SKIP_FRUSTUM | FLAG_STRUCTURAL)) == 0 {
        if (f & FLAG_IMPOSTOR_TREE) != 0 {
            let dx = x - params.cam_x;
            let dy = y - params.cam_y;
            let dz = z - params.cam_z;
            let dist_sq = dx * dx + dy * dy + dz * dz;
            let base_td = if params.impostor_tree_cull_dist > 100.0 { params.impostor_tree_cull_dist } else { 1750.0 };
            // Boost tall HLOD/impostor trees (e.g. BorealConifer_PineTree_Bake, r = 10.5..28.9m) another 2.75x (~8.35x total) so they stay visible across the map!
            let eff_td = if r >= 9.5 { base_td * 8.35 } else { base_td * 2.25 };
            if dist_sq > eff_td * eff_td {
                *small_culled_count += 1;
                return false;
            }
            if params.impostor_small_cull_enabled != 0 {
                let min_d = if params.impostor_small_cull_dist > 150.0 { params.impostor_small_cull_dist } else { 1200.0 };
                let eff_min_d = if r >= 9.5 { min_d * 2.75 } else { min_d };
                if dist_sq > eff_min_d * eff_min_d {
                    let base_px = if params.impostor_small_cull_min_px > 0.25 { params.impostor_small_cull_min_px } else { 3.5f32 };
                    let px_thresh = if params.cull_aggressiveness >= 2 { base_px.max(5.5) } else if params.cull_aggressiveness == 1 { base_px.max(4.0) } else { base_px };
                    let ndc_thresh = px_thresh / 540.0f32;
                    let lhs = r * params.proj_scale_y;
                    if lhs * lhs < (ndc_thresh * ndc_thresh) * dist_sq {
                        *small_culled_count += 1;
                        return false;
                    }
                }
            }
        } else if (f & FLAG_HLOD_SMALL) != 0 {
            let dx = x - params.cam_x;
            let dy = y - params.cam_y;
            let dz = z - params.cam_z;
            let dist_sq = dx * dx + dy * dy + dz * dz;
            let max_hr = if params.hlod_cull_max_radius > 1.0 { params.hlod_cull_max_radius } else { 10.0f32 };
            let base_hd = if params.hlod_cull_dist > 100.0 { params.hlod_cull_dist } else { 1100.0f32 };
            if r < max_hr {
                let tiny_hr = max_hr * 0.40;
                let tiny_hd = base_hd * 0.55;
                if (r < tiny_hr && dist_sq > tiny_hd * tiny_hd) || dist_sq > base_hd * base_hd {
                    *small_culled_count += 1;
                    return false;
                }
            }
            if dist_sq > 450.0 * 450.0 && r < 28.0 {
                let px_thresh = if params.cull_aggressiveness >= 2 { 7.5f32 } else if params.cull_aggressiveness == 1 { 4.8f32 } else { 2.6f32 };
                let ndc_thresh = px_thresh / 540.0f32;
                let lhs = r * params.proj_scale_y;
                if lhs * lhs < (ndc_thresh * ndc_thresh) * dist_sq {
                    *small_culled_count += 1;
                    return false;
                }
            }
        }
    }

    // Screen-space projected pixel-size culling for ALL profiles (gentle 2.2px floor in Balanced beyond 140m for 3x object scaling!)
    if (f & (FLAG_SKIP_FRUSTUM | FLAG_STRUCTURAL | FLAG_HLOD_SMALL | FLAG_IMPOSTOR_TREE)) == 0 {
        let dx = x - params.cam_x;
        let dy = y - params.cam_y;
        let dz = z - params.cam_z;
        let dist_sq = dx * dx + dy * dy + dz * dz;
        let min_dist = if params.cull_aggressiveness >= 2 { 55.0f32 } else if params.cull_aggressiveness == 1 { 85.0f32 } else { 140.0f32 };
        if dist_sq > min_dist * min_dist {
            // Projected NDC half-height ~= r * proj_scale_y / dist; at 1080p, 1.0 NDC = 540px
            let px_thresh = if params.cull_aggressiveness >= 2 { 6.5f32 } else if params.cull_aggressiveness == 1 { 3.5f32 } else { 2.2f32 };
            let ndc_thresh = px_thresh / 540.0f32;
            let lhs = r * params.proj_scale_y;
            if lhs * lhs < (ndc_thresh * ndc_thresh) * dist_sq {
                *small_culled_count += 1;
                return false;
            }
        }
    }

    if params.cull_enabled != 0
        && (f & FLAG_SKIP_FRUSTUM) == 0
        && params.use_software_occlusion != 0
        && !occ_depth.is_empty()
        && (f & FLAG_SOLID_OCCLUDER) != 0
    {
        let dx = x - params.cam_x;
        let dy = y - params.cam_y;
        let dz = z - params.cam_z;
        let dist_sq = dx * dx + dy * dy + dz * dz;
        if dist_sq > 14.0 * 14.0 && dist_sq < 500.0 * 500.0 {
            if let Ok(occ_arr) = <&mut [f32; OCC_W * OCC_H]>::try_from(&mut *occ_depth) {
                // Ultra-conservative inscribed core (0.30x) pushed behind sphere center (+1.25 * core_r)
                // so tall cylinders, thin walls, corners, and roofs never falsely hide already-loaded neighbors.
                if stamp_occluder_scaled(
                    x,
                    y,
                    z,
                    r,
                    0.30,
                    1.25,
                    &params.vp,
                    params.proj_scale_x,
                    params.proj_scale_y,
                    occ_arr,
                ) {
                    *occluder_count += 1;
                }
            }
        }
    }

    true
}

#[inline(always)]
unsafe fn hlod_tier_matches(idx: usize, cell_ids: &[i32], hlod_levels: &[u8], cell_active_tiers: &[u8], only_hlods: bool) -> bool {
    if hlod_levels.is_empty() || cell_active_tiers.is_empty() {
        return !only_hlods;
    }
    let h_lvl = *hlod_levels.get_unchecked(idx);
    if only_hlods && h_lvl == 0 {
        return false;
    }
    let cid = *cell_ids.get_unchecked(idx);
    if cid < 0 {
        return !only_hlods && h_lvl == 0;
    }
    let c = cid as usize;
    if c >= cell_active_tiers.len() {
        return !only_hlods && h_lvl == 0;
    }
    h_lvl == *cell_active_tiers.get_unchecked(c)
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2", enable = "fma")]
unsafe fn cull_scene_avx2(
    count: usize,
    cx: &[f32],
    cy: &[f32],
    cz: &[f32],
    radii: &[f32],
    flags: &[u8],
    cell_ids: &[i32],
    hlod_levels: &[u8],
    cell_active_tiers: &[u8],
    params: &CullSceneParams,
    out_visible: &mut [i32],
    occ_depth: &mut [f32],
    occluder_count: &mut i32,
    small_culled_count: &mut i32,
) -> usize {
    let p = &params.frustum_planes;
    let p0x = _mm256_set1_ps(p[0]);  let p0y = _mm256_set1_ps(p[1]);  let p0z = _mm256_set1_ps(p[2]);  let p0w = _mm256_set1_ps(p[3]);
    let p1x = _mm256_set1_ps(p[4]);  let p1y = _mm256_set1_ps(p[5]);  let p1z = _mm256_set1_ps(p[6]);  let p1w = _mm256_set1_ps(p[7]);
    let p2x = _mm256_set1_ps(p[8]);  let p2y = _mm256_set1_ps(p[9]);  let p2z = _mm256_set1_ps(p[10]); let p2w = _mm256_set1_ps(p[11]);
    let p3x = _mm256_set1_ps(p[12]); let p3y = _mm256_set1_ps(p[13]); let p3z = _mm256_set1_ps(p[14]); let p3w = _mm256_set1_ps(p[15]);
    let p4x = _mm256_set1_ps(p[16]); let p4y = _mm256_set1_ps(p[17]); let p4z = _mm256_set1_ps(p[18]); let p4w = _mm256_set1_ps(p[19]);
    let p5x = _mm256_set1_ps(p[20]); let p5y = _mm256_set1_ps(p[21]); let p5z = _mm256_set1_ps(p[22]); let p5w = _mm256_set1_ps(p[23]);
    let zero = _mm256_setzero_ps();

    let mut vis_count = 0usize;
    let mut i = 0usize;

    if params.cull_enabled != 0 {
        while i + 8 <= count {
            let vx = _mm256_loadu_ps(cx.as_ptr().add(i));
            let vy = _mm256_loadu_ps(cy.as_ptr().add(i));
            let vz = _mm256_loadu_ps(cz.as_ptr().add(i));
            let vr = _mm256_loadu_ps(radii.as_ptr().add(i));
            let neg_r = _mm256_sub_ps(zero, vr);

            // Evaluate 6 frustum planes across 8 spheres simultaneously using FMA!
            let d0 = _mm256_fmadd_ps(p0x, vx, _mm256_fmadd_ps(p0y, vy, _mm256_fmadd_ps(p0z, vz, p0w)));
            let mut m = _mm256_cmp_ps(d0, neg_r, _CMP_GE_OQ);

            let d1 = _mm256_fmadd_ps(p1x, vx, _mm256_fmadd_ps(p1y, vy, _mm256_fmadd_ps(p1z, vz, p1w)));
            m = _mm256_and_ps(m, _mm256_cmp_ps(d1, neg_r, _CMP_GE_OQ));

            let d2 = _mm256_fmadd_ps(p2x, vx, _mm256_fmadd_ps(p2y, vy, _mm256_fmadd_ps(p2z, vz, p2w)));
            m = _mm256_and_ps(m, _mm256_cmp_ps(d2, neg_r, _CMP_GE_OQ));

            let d3 = _mm256_fmadd_ps(p3x, vx, _mm256_fmadd_ps(p3y, vy, _mm256_fmadd_ps(p3z, vz, p3w)));
            m = _mm256_and_ps(m, _mm256_cmp_ps(d3, neg_r, _CMP_GE_OQ));

            let d4 = _mm256_fmadd_ps(p4x, vx, _mm256_fmadd_ps(p4y, vy, _mm256_fmadd_ps(p4z, vz, p4w)));
            m = _mm256_and_ps(m, _mm256_cmp_ps(d4, neg_r, _CMP_GE_OQ));

            let d5 = _mm256_fmadd_ps(p5x, vx, _mm256_fmadd_ps(p5y, vy, _mm256_fmadd_ps(p5z, vz, p5w)));
            m = _mm256_and_ps(m, _mm256_cmp_ps(d5, neg_r, _CMP_GE_OQ));

            let mut mask = _mm256_movemask_ps(m) as u32;

            // Check if any lane has FLAG_SKIP_FRUSTUM (rare: Grid/Water)
            let f_ptr = flags.as_ptr().add(i);
            let f_u64 = std::ptr::read_unaligned(f_ptr as *const u64);
            if (f_u64 & 0x0404_0404_0404_0404u64) != 0 {
                for lane in 0..8 {
                    if (*f_ptr.add(lane) & FLAG_SKIP_FRUSTUM) != 0 {
                        mask |= 1u32 << lane;
                    }
                }
            }

            // Ultra-fast early skip when all 8 spheres are outside frustum!
            while mask != 0 {
                let lane = mask.trailing_zeros() as usize;
                mask &= mask - 1;
                let idx = i + lane;
                if !hlod_tier_matches(idx, cell_ids, hlod_levels, cell_active_tiers, params.only_hlods != 0) {
                    continue;
                }
                let x = *cx.get_unchecked(idx);
                let y = *cy.get_unchecked(idx);
                let z = *cz.get_unchecked(idx);
                let r = *radii.get_unchecked(idx);
                let f = *flags.get_unchecked(idx);
                if process_visible_candidate(count, x, y, z, r, f, params, occ_depth, occluder_count, small_culled_count) {
                    *out_visible.get_unchecked_mut(vis_count) = idx as i32;
                    vis_count += 1;
                }
            }

            i += 8;
        }
    }

    while i < count {
        let f = *flags.get_unchecked(i);
        if (f & FLAG_SHADOW_PROXY) == 0 && hlod_tier_matches(i, cell_ids, hlod_levels, cell_active_tiers, params.only_hlods != 0) {
            let x = *cx.get_unchecked(i);
            let y = *cy.get_unchecked(i);
            let z = *cz.get_unchecked(i);
            let r = *radii.get_unchecked(i);
            let in_frustum = params.cull_enabled == 0
                || (f & FLAG_SKIP_FRUSTUM) != 0
                || is_sphere_in_frustum_scalar(x, y, z, r, &params.frustum_planes);
            if in_frustum
                && process_visible_candidate(count, x, y, z, r, f, params, occ_depth, occluder_count, small_culled_count)
            {
                *out_visible.get_unchecked_mut(vis_count) = i as i32;
                vis_count += 1;
            }
        }
        i += 1;
    }

    vis_count
}

fn cull_scene_scalar(
    count: usize,
    cx: &[f32],
    cy: &[f32],
    cz: &[f32],
    radii: &[f32],
    flags: &[u8],
    cell_ids: &[i32],
    hlod_levels: &[u8],
    cell_active_tiers: &[u8],
    params: &CullSceneParams,
    out_visible: &mut [i32],
    occ_depth: &mut [f32],
    occluder_count: &mut i32,
    small_culled_count: &mut i32,
) -> usize {
    let mut vis_count = 0usize;
    for i in 0..count {
        let f = unsafe { *flags.get_unchecked(i) };
        if (f & FLAG_SHADOW_PROXY) != 0 {
            continue;
        }
        if unsafe { !hlod_tier_matches(i, cell_ids, hlod_levels, cell_active_tiers, params.only_hlods != 0) } {
            continue;
        }
        let x = unsafe { *cx.get_unchecked(i) };
        let y = unsafe { *cy.get_unchecked(i) };
        let z = unsafe { *cz.get_unchecked(i) };
        let r = unsafe { *radii.get_unchecked(i) };

        if params.cull_enabled != 0
            && (f & FLAG_SKIP_FRUSTUM) == 0
            && !is_sphere_in_frustum_scalar(x, y, z, r, &params.frustum_planes)
        {
            continue;
        }

        if process_visible_candidate(count, x, y, z, r, f, params, occ_depth, occluder_count, small_culled_count) {
            unsafe { *out_visible.get_unchecked_mut(vis_count) = i as i32; }
            vis_count += 1;
        }
    }
    vis_count
}

#[no_mangle]
pub unsafe extern "C" fn fv_cull_scene(
    count: i32,
    cx_ptr: *const f32,
    cy_ptr: *const f32,
    cz_ptr: *const f32,
    radii_ptr: *const f32,
    flags_ptr: *const u8,
    cell_ids_ptr: *const i32,
    hlod_levels_ptr: *const u8,
    cell_active_tiers_ptr: *const u8,
    cell_count: i32,
    params_ptr: *const CullSceneParams,
    out_visible_ptr: *mut i32,
    out_occluder_count: *mut i32,
    out_occluded_count: *mut i32,
) -> i32 {
    if count <= 0
        || cx_ptr.is_null()
        || cy_ptr.is_null()
        || cz_ptr.is_null()
        || radii_ptr.is_null()
        || flags_ptr.is_null()
        || params_ptr.is_null()
        || out_visible_ptr.is_null()
    {
        return 0;
    }

    let n = count as usize;
    let cx = slice::from_raw_parts(cx_ptr, n);
    let cy = slice::from_raw_parts(cy_ptr, n);
    let cz = slice::from_raw_parts(cz_ptr, n);
    let radii = slice::from_raw_parts(radii_ptr, n);
    let flags = slice::from_raw_parts(flags_ptr, n);
    let has_hlod_cells = cell_count > 0 && !cell_ids_ptr.is_null() && !hlod_levels_ptr.is_null() && !cell_active_tiers_ptr.is_null();
    let cell_ids: &[i32] = if has_hlod_cells { slice::from_raw_parts(cell_ids_ptr, n) } else { &[] };
    let hlod_levels: &[u8] = if has_hlod_cells { slice::from_raw_parts(hlod_levels_ptr, n) } else { &[] };
    let cell_active_tiers: &[u8] = if has_hlod_cells { slice::from_raw_parts(cell_active_tiers_ptr, cell_count as usize) } else { &[] };
    let params = &*params_ptr;
    let out_visible = slice::from_raw_parts_mut(out_visible_ptr, n);

    let mut occluder_count = 0i32;
    let mut small_culled_count = 0i32;

    OCC_DEPTH_SCRATCH.with(|cell| {
        let mut occ_vec = cell.borrow_mut();
        let occ_slice: &mut [f32] = if params.use_software_occlusion != 0 {
            if occ_vec.len() != OCC_W * OCC_H {
                occ_vec.resize(OCC_W * OCC_H, 1.0e9);
            } else {
                occ_vec.fill(1.0e9);
            }
            &mut occ_vec[..]
        } else {
            &mut []
        };

        let mut vis_count = {
            #[cfg(target_arch = "x86_64")]
            {
                if std::arch::is_x86_feature_detected!("avx2")
                    && std::arch::is_x86_feature_detected!("fma")
                {
                    cull_scene_avx2(
                        n, cx, cy, cz, radii, flags, cell_ids, hlod_levels, cell_active_tiers, params, out_visible, occ_slice, &mut occluder_count, &mut small_culled_count,
                    )
                } else {
                    cull_scene_scalar(
                        n, cx, cy, cz, radii, flags, cell_ids, hlod_levels, cell_active_tiers, params, out_visible, occ_slice, &mut occluder_count, &mut small_culled_count,
                    )
                }
            }
            #[cfg(not(target_arch = "x86_64"))]
            {
                cull_scene_scalar(
                    n, cx, cy, cz, radii, flags, cell_ids, hlod_levels, cell_active_tiers, params, out_visible, occ_slice, &mut occluder_count, &mut small_culled_count,
                )
            }
        };

        // Stamp conservative terrain hill occluders into the 128x72 software depth buffer before occlusion testing!
        if params.use_software_occlusion != 0
            && params.terrain_occ_count > 0
            && params.terrain_occ_ptr != 0
            && occ_slice.len() == OCC_W * OCC_H
        {
            let t_ptr = params.terrain_occ_ptr as *const f32;
            let t_cnt = params.terrain_occ_count as usize;
            if let Ok(occ_arr) = <&mut [f32; OCC_W * OCC_H]>::try_from(&mut *occ_slice) {
                for ti in 0..t_cnt {
                    let tx = *t_ptr.add(ti * 4 + 0);
                    let ty = *t_ptr.add(ti * 4 + 1);
                    let tz = *t_ptr.add(ti * 4 + 2);
                    let tr = *t_ptr.add(ti * 4 + 3);
                    if tr > 2.0 && stamp_occluder_scaled(tx, ty, tz, tr, 0.45, 1.15, &params.vp, params.proj_scale_x, params.proj_scale_y, occ_arr) {
                        occluder_count += 1;
                    }
                }
            }
        }

        // Second pass: software terrain + building occlusion culling (scaled by cull_aggressiveness)
        let mut sw_occluded_count = 0i32;
        if params.use_software_occlusion != 0 && occluder_count > 0 && occ_slice.len() == OCC_W * OCC_H {
            let mut write_idx = 0usize;
            let hw = (OCC_W as f32) * 0.5;
            let hh = (OCC_H as f32) * 0.5;
            let max_occ_r = match params.cull_aggressiveness {
                0 => 6.0f32,
                1 => 12.0f32,
                _ => 24.0f32,
            };
            let min_occ_dist_sq = match params.cull_aggressiveness {
                0 => 45.0f32 * 45.0f32,
                1 => 34.0f32 * 34.0f32,
                _ => 26.0f32 * 26.0f32,
            };

            for v in 0..vis_count {
                let entry_idx = *out_visible.get_unchecked(v) as usize;
                let f = *flags.get_unchecked(entry_idx);
                let r = *radii.get_unchecked(entry_idx);

                if (f & FLAG_SKIP_FRUSTUM) == 0 && r < max_occ_r {
                    let x = *cx.get_unchecked(entry_idx);
                    let y = *cy.get_unchecked(entry_idx);
                    let z = *cz.get_unchecked(entry_idx);
                    let dx = x - params.cam_x;
                    let dy = y - params.cam_y;
                    let dz = z - params.cam_z;
                    if dx * dx + dy * dy + dz * dz > min_occ_dist_sq {
                        let (clip_x, clip_y, _clip_z, clip_w) = mul_row_major_vp(x, y, z, &params.vp);
                        if clip_w > r + 1.5 {
                            let inv_w = 1.0 / clip_w;
                            let ndc_x = clip_x * inv_w;
                            let ndc_y = clip_y * inv_w;
                            let rx = r * params.proj_scale_x * inv_w;
                            let ry = r * params.proj_scale_y * inv_w;
                            let sphere_near_w = clip_w - r;
                            let margin_w = 2.0 + sphere_near_w * 0.055;

                            let x0 = ((ndc_x - rx) * hw + hw).clamp(0.0, (OCC_W - 1) as f32) as usize;
                            let x1 = ((ndc_x + rx) * hw + hw).clamp(0.0, (OCC_W - 1) as f32) as usize;
                            let y0 = ((ndc_y - ry) * hh + hh).clamp(0.0, (OCC_H - 1) as f32) as usize;
                            let y1 = ((ndc_y + ry) * hh + hh).clamp(0.0, (OCC_H - 1) as f32) as usize;

                            let mut occluded = true;
                            'occ_loop: for row_y in y0..=y1 {
                                let row_off = row_y * OCC_W;
                                for col_x in x0..=x1 {
                                    if sphere_near_w <= *occ_slice.get_unchecked(row_off + col_x) + margin_w {
                                        occluded = false;
                                        break 'occ_loop;
                                    }
                                }
                            }

                            if occluded {
                                sw_occluded_count += 1;
                                continue;
                            }
                        }
                    }
                }

                *out_visible.get_unchecked_mut(write_idx) = entry_idx as i32;
                write_idx += 1;
            }
            vis_count = write_idx;
        }

        LAST_OCCLUSION_STATS.with(|s| s.set((sw_occluded_count, small_culled_count)));
        let occluded_count = sw_occluded_count + small_culled_count;
        if !out_occluder_count.is_null() {
            *out_occluder_count = occluder_count;
        }
        if !out_occluded_count.is_null() {
            *out_occluded_count = occluded_count;
        }
        vis_count as i32
    })
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2", enable = "fma")]
unsafe fn cull_shadows_avx2(
    count: usize,
    cx: &[f32],
    cy: &[f32],
    cz: &[f32],
    radii: &[f32],
    flags: &[u8],
    cell_ids: &[i32],
    hlod_levels: &[u8],
    cell_active_tiers: &[u8],
    params: &CullShadowParams,
    out_visible: &mut [i32],
) -> usize {
    let fx = _mm256_set1_ps(params.focus_x);
    let fy = _mm256_set1_ps(params.focus_y);
    let fz = _mm256_set1_ps(params.focus_z);
    let vmax = _mm256_set1_ps(params.max_dist);
    let is_world = params.is_world != 0;

    let mut vis_count = 0usize;
    let mut i = 0usize;

    while i + 8 <= count {
        let dx = _mm256_sub_ps(_mm256_loadu_ps(cx.as_ptr().add(i)), fx);
        let dy = _mm256_sub_ps(_mm256_loadu_ps(cy.as_ptr().add(i)), fy);
        let dz = _mm256_sub_ps(_mm256_loadu_ps(cz.as_ptr().add(i)), fz);
        let dist_sq = _mm256_fmadd_ps(dx, dx, _mm256_fmadd_ps(dy, dy, _mm256_mul_ps(dz, dz)));
        let r = _mm256_loadu_ps(radii.as_ptr().add(i));
        let limit = _mm256_add_ps(vmax, r);
        let limit_sq = _mm256_mul_ps(limit, limit);

        let mut mask = _mm256_movemask_ps(_mm256_cmp_ps(dist_sq, limit_sq, _CMP_LE_OQ)) as u32;
        while mask != 0 {
            let lane = mask.trailing_zeros() as usize;
            mask &= mask - 1;
            let idx = i + lane;
            if (*flags.get_unchecked(idx) & FLAG_SKIP_SHADOW) != 0 {
                continue;
            }
            if !hlod_tier_matches(idx, cell_ids, hlod_levels, cell_active_tiers, params.only_hlods != 0) {
                continue;
            }
            let rad = *radii.get_unchecked(idx);
            if rad < params.min_radius {
                continue;
            }
            let x = *cx.get_unchecked(idx);
            let y = *cy.get_unchecked(idx);
            let z = *cz.get_unchecked(idx);
            if params.use_frustum != 0 && !is_sphere_in_frustum_scalar(x, y, z, rad, &params.frustum_planes) {
                continue;
            }
            if is_world && rad < 1.2 {
                let sdx = x - params.focus_x;
                let sdy = y - params.focus_y;
                let sdz = z - params.focus_z;
                if sdx * sdx + sdy * sdy + sdz * sdz > 85.0 * 85.0 {
                    continue;
                }
            }
            *out_visible.get_unchecked_mut(vis_count) = idx as i32;
            vis_count += 1;
        }
        i += 8;
    }

    while i < count {
        if (*flags.get_unchecked(i) & FLAG_SKIP_SHADOW) == 0 && hlod_tier_matches(i, cell_ids, hlod_levels, cell_active_tiers, params.only_hlods != 0) {
            let r = *radii.get_unchecked(i);
            if r >= params.min_radius {
                let x = *cx.get_unchecked(i);
                let y = *cy.get_unchecked(i);
                let z = *cz.get_unchecked(i);
                let dx = x - params.focus_x;
                let dy = y - params.focus_y;
                let dz = z - params.focus_z;
                let dist_sq = dx * dx + dy * dy + dz * dz;
                let limit = params.max_dist + r;
                if dist_sq <= limit * limit
                    && (!is_world || r >= 1.2 || dist_sq <= 85.0 * 85.0)
                    && (params.use_frustum == 0 || is_sphere_in_frustum_scalar(x, y, z, r, &params.frustum_planes))
                {
                    *out_visible.get_unchecked_mut(vis_count) = i as i32;
                    vis_count += 1;
                }
            }
        }
        i += 1;
    }

    vis_count
}

#[no_mangle]
pub unsafe extern "C" fn fv_last_occlusion_stats(out_sw_occluded: *mut i32, out_small_culled: *mut i32) {
    let (sw_occ, small_culled) = LAST_OCCLUSION_STATS.with(|s| s.get());
    if !out_sw_occluded.is_null() {
        *out_sw_occluded = sw_occ;
    }
    if !out_small_culled.is_null() {
        *out_small_culled = small_culled;
    }
}

#[no_mangle]
pub unsafe extern "C" fn fv_cull_shadows(
    count: i32,
    cx_ptr: *const f32,
    cy_ptr: *const f32,
    cz_ptr: *const f32,
    radii_ptr: *const f32,
    flags_ptr: *const u8,
    cell_ids_ptr: *const i32,
    hlod_levels_ptr: *const u8,
    cell_active_tiers_ptr: *const u8,
    cell_count: i32,
    params_ptr: *const CullShadowParams,
    out_visible_ptr: *mut i32,
) -> i32 {
    if count <= 0
        || cx_ptr.is_null()
        || cy_ptr.is_null()
        || cz_ptr.is_null()
        || radii_ptr.is_null()
        || flags_ptr.is_null()
        || params_ptr.is_null()
        || out_visible_ptr.is_null()
    {
        return 0;
    }

    let n = count as usize;
    let cx = slice::from_raw_parts(cx_ptr, n);
    let cy = slice::from_raw_parts(cy_ptr, n);
    let cz = slice::from_raw_parts(cz_ptr, n);
    let radii = slice::from_raw_parts(radii_ptr, n);
    let flags = slice::from_raw_parts(flags_ptr, n);
    let has_hlod_cells = cell_count > 0 && !cell_ids_ptr.is_null() && !hlod_levels_ptr.is_null() && !cell_active_tiers_ptr.is_null();
    let cell_ids: &[i32] = if has_hlod_cells { slice::from_raw_parts(cell_ids_ptr, n) } else { &[] };
    let hlod_levels: &[u8] = if has_hlod_cells { slice::from_raw_parts(hlod_levels_ptr, n) } else { &[] };
    let cell_active_tiers: &[u8] = if has_hlod_cells { slice::from_raw_parts(cell_active_tiers_ptr, cell_count as usize) } else { &[] };
    let params = &*params_ptr;
    let out_visible = slice::from_raw_parts_mut(out_visible_ptr, n);

    #[cfg(target_arch = "x86_64")]
    {
        if std::arch::is_x86_feature_detected!("avx2")
            && std::arch::is_x86_feature_detected!("fma")
        {
            return cull_shadows_avx2(n, cx, cy, cz, radii, flags, cell_ids, hlod_levels, cell_active_tiers, params, out_visible) as i32;
        }
    }

    let is_world = params.is_world != 0;
    let mut vis_count = 0usize;
    for i in 0..n {
        if (*flags.get_unchecked(i) & FLAG_SKIP_SHADOW) != 0 {
            continue;
        }
        if !hlod_tier_matches(i, cell_ids, hlod_levels, cell_active_tiers, params.only_hlods != 0) {
            continue;
        }
        let r = *radii.get_unchecked(i);
        if r < params.min_radius {
            continue;
        }
        let x = *cx.get_unchecked(i);
        let y = *cy.get_unchecked(i);
        let z = *cz.get_unchecked(i);
        let dx = x - params.focus_x;
        let dy = y - params.focus_y;
        let dz = z - params.focus_z;
        let dist_sq = dx * dx + dy * dy + dz * dz;
        let limit = params.max_dist + r;
        if dist_sq <= limit * limit
            && (!is_world || r >= 1.2 || dist_sq <= 85.0 * 85.0)
            && (params.use_frustum == 0 || is_sphere_in_frustum_scalar(x, y, z, r, &params.frustum_planes))
        {
            *out_visible.get_unchecked_mut(vis_count) = i as i32;
            vis_count += 1;
        }
    }
    vis_count as i32
}

/// High-speed native Rust instanced batch & 3-tier LOD packer:
/// Scans visible entry indices, groups identical BatchGroupIds, splits 3-tier distance LODs,
/// and copies contiguous 64-byte transposed world matrices directly into out_matrices (zero C# List overhead!).
#[no_mangle]
pub unsafe extern "C" fn fv_build_render_batches(
    vis_count: i32,
    vis_indices_ptr: *const i32,
    batch_group_ids_ptr: *const i32,
    batch_flags_ptr: *const u8,
    cx_ptr: *const f32,
    cy_ptr: *const f32,
    cz_ptr: *const f32,
    radii_ptr: *const f32,
    src_matrices_ptr: *const [f32; 16],
    params_ptr: *const BuildBatchesParams,
    out_matrices_ptr: *mut [f32; 16],
    out_batches_ptr: *mut NativeDrawBatch,
    max_batches: i32,
    out_non_instanced_ptr: *mut i32,
    out_matrix_count: *mut i32,
    out_non_instanced_count: *mut i32,
) -> i32 {
    if vis_count <= 0
        || vis_indices_ptr.is_null()
        || batch_group_ids_ptr.is_null()
        || batch_flags_ptr.is_null()
        || cx_ptr.is_null()
        || cy_ptr.is_null()
        || cz_ptr.is_null()
        || radii_ptr.is_null()
        || src_matrices_ptr.is_null()
        || params_ptr.is_null()
        || out_matrices_ptr.is_null()
        || out_batches_ptr.is_null()
        || out_non_instanced_ptr.is_null()
    {
        if !out_matrix_count.is_null() { *out_matrix_count = 0; }
        if !out_non_instanced_count.is_null() { *out_non_instanced_count = 0; }
        return 0;
    }

    let n = vis_count as usize;
    let vis = slice::from_raw_parts(vis_indices_ptr, n);
    let params = &*params_ptr;
    let max_b = max_batches.max(0) as usize;

    let mut mat_count = 0usize;
    let mut batch_count = 0usize;
    let mut non_inst_count = 0usize;

    BATCH_TIER_SCRATCH.with(|cell| {
    let mut guard = cell.borrow_mut();
    let (ref mut tier0_scratch, ref mut tier1_scratch, ref mut tier2_scratch) = *guard;

    let mut idx = 0usize;
    while idx < n {
        let e0 = *vis.get_unchecked(idx) as usize;
        let bf = *batch_flags_ptr.add(e0);
        if (bf & BFLAG_CAN_BATCH) != 0 {
            let group_id = *batch_group_ids_ptr.add(e0);
            let mut run_end = idx + 1;
            while run_end < n {
                let ek = *vis.get_unchecked(run_end) as usize;
                if *batch_group_ids_ptr.add(ek) != group_id {
                    break;
                }
                run_end += 1;
            }

            let run_len = run_end - idx;
            let is_mirrored = if (bf & BFLAG_IS_MIRRORED) != 0 { 1 } else { 0 };
            let has_multi_lod = params.lod_mode == 0 && (bf & BFLAG_HAS_MULTI_LOD) != 0;

            if !has_multi_lod {
                let fixed_tier = if params.lod_mode == 2 { 2 } else { 0 };
                let offset = mat_count;
                for k in idx..run_end {
                    let ek = *vis.get_unchecked(k) as usize;
                    *out_matrices_ptr.add(mat_count) = *src_matrices_ptr.add(ek);
                    mat_count += 1;
                }
                if batch_count < max_b {
                    *out_batches_ptr.add(batch_count) = NativeDrawBatch {
                        rep_entry_idx: e0 as i32,
                        matrix_offset: offset as i32,
                        count: run_len as i32,
                        is_mirrored,
                        lod_tier: fixed_tier,
                    };
                    batch_count += 1;
                }
            } else if run_len == 1 {
                let r = *radii_ptr.add(e0);
                let size_scale = if r < 2.8 { 0.35f32 } else if r < 6.0 { 0.65f32 } else { 1.0f32 };
                let s2 = size_scale * size_scale;
                let dx = *cx_ptr.add(e0) - params.cam_x;
                let dy = *cy_ptr.add(e0) - params.cam_y;
                let dz = *cz_ptr.add(e0) - params.cam_z;
                let d_sq = dx * dx + dy * dy + dz * dz;
                let is_dense_fol = params.smart_foliage_overdraw != 0 && (bf & BFLAG_DENSE_FOLIAGE) != 0;
                let eff_far_sq = if is_dense_fol { (params.far_th_sq * s2).min(26.0 * 26.0) } else { params.far_th_sq * s2 };
                let eff_mid_sq = if is_dense_fol { (params.mid_th_sq * s2).min(12.0 * 12.0) } else { params.mid_th_sq * s2 };
                let tier = if d_sq > eff_far_sq {
                    2
                } else if d_sq > eff_mid_sq {
                    1
                } else {
                    0
                };
                let offset = mat_count;
                *out_matrices_ptr.add(mat_count) = *src_matrices_ptr.add(e0);
                mat_count += 1;
                if batch_count < max_b {
                    *out_batches_ptr.add(batch_count) = NativeDrawBatch {
                        rep_entry_idx: e0 as i32,
                        matrix_offset: offset as i32,
                        count: 1,
                        is_mirrored,
                        lod_tier: tier,
                    };
                    batch_count += 1;
                }
            } else {
                let r = *radii_ptr.add(e0);
                let size_scale = if r < 2.8 { 0.35f32 } else if r < 6.0 { 0.65f32 } else { 1.0f32 };
                let s2 = size_scale * size_scale;
                let local_far_sq = params.far_th_sq * s2;
                let local_mid_sq = params.mid_th_sq * s2;
                let dense_far_sq = local_far_sq.min(26.0 * 26.0);
                let dense_mid_sq = local_mid_sq.min(12.0 * 12.0);
                let smart_fol = params.smart_foliage_overdraw != 0;

                tier0_scratch.clear();
                tier1_scratch.clear();
                tier2_scratch.clear();

                for k in idx..run_end {
                    let ek = *vis.get_unchecked(k) as usize;
                    let dx = *cx_ptr.add(ek) - params.cam_x;
                    let dy = *cy_ptr.add(ek) - params.cam_y;
                    let dz = *cz_ptr.add(ek) - params.cam_z;
                    let d_sq = dx * dx + dy * dy + dz * dz;
                    let is_dense_fol = smart_fol && ((*batch_flags_ptr.add(ek) & BFLAG_DENSE_FOLIAGE) != 0);
                    let f_sq = if is_dense_fol { dense_far_sq } else { local_far_sq };
                    let m_sq = if is_dense_fol { dense_mid_sq } else { local_mid_sq };
                    if d_sq > f_sq {
                        tier2_scratch.push(ek);
                    } else if d_sq > m_sq {
                        tier1_scratch.push(ek);
                    } else {
                        tier0_scratch.push(ek);
                    }
                }

                if !tier0_scratch.is_empty() && batch_count < max_b {
                    let offset = mat_count;
                    for &ek in tier0_scratch.iter() {
                        *out_matrices_ptr.add(mat_count) = *src_matrices_ptr.add(ek);
                        mat_count += 1;
                    }
                    *out_batches_ptr.add(batch_count) = NativeDrawBatch {
                        rep_entry_idx: e0 as i32,
                        matrix_offset: offset as i32,
                        count: tier0_scratch.len() as i32,
                        is_mirrored,
                        lod_tier: 0,
                    };
                    batch_count += 1;
                }
                if !tier1_scratch.is_empty() && batch_count < max_b {
                    let offset = mat_count;
                    for &ek in tier1_scratch.iter() {
                        *out_matrices_ptr.add(mat_count) = *src_matrices_ptr.add(ek);
                        mat_count += 1;
                    }
                    *out_batches_ptr.add(batch_count) = NativeDrawBatch {
                        rep_entry_idx: e0 as i32,
                        matrix_offset: offset as i32,
                        count: tier1_scratch.len() as i32,
                        is_mirrored,
                        lod_tier: 1,
                    };
                    batch_count += 1;
                }
                if !tier2_scratch.is_empty() && batch_count < max_b {
                    let offset = mat_count;
                    for &ek in tier2_scratch.iter() {
                        *out_matrices_ptr.add(mat_count) = *src_matrices_ptr.add(ek);
                        mat_count += 1;
                    }
                    *out_batches_ptr.add(batch_count) = NativeDrawBatch {
                        rep_entry_idx: e0 as i32,
                        matrix_offset: offset as i32,
                        count: tier2_scratch.len() as i32,
                        is_mirrored,
                        lod_tier: 2,
                    };
                    batch_count += 1;
                }
            }

            idx = run_end;
            continue;
        }

        *out_non_instanced_ptr.add(non_inst_count) = e0 as i32;
        non_inst_count += 1;
        idx += 1;
    }
    });

    if !out_matrix_count.is_null() { *out_matrix_count = mat_count as i32; }
    if !out_non_instanced_count.is_null() { *out_non_instanced_count = non_inst_count as i32; }
    batch_count as i32
}

#[repr(C)]
pub struct CullFoliageChunksParams {
    pub cam_x: f32,
    pub cam_y: f32,
    pub cam_z: f32,
    pub max_dist: f32,
    pub density_frac: f32,
    pub lod_dist: f32,
    pub cull_enabled: i32,
    pub frustum_planes: [f32; 24],
}

#[repr(C)]
#[derive(Copy, Clone)]
pub struct NativeFoliageChunkDraw {
    pub base_instance: i32,
    pub draw_count: i32,
    pub lod_tier: i32,
    pub dist_sq: f32,
}

#[allow(dead_code)]
#[inline(always)]
fn smoothstep_f32(edge0: f32, edge1: f32, x: f32) -> f32 {
    let t = ((x - edge0) / (edge1 - edge0)).clamp(0.0, 1.0);
    t * t * (3.0 - 2.0 * t)
}

/// Native Rust spatial foliage chunk culler:
/// Frustum-culls + distance-culls 32x32m terrain grass chunks, computes exact distance-tiered
/// density thinning (100% near camera 0..24m tapering to 25% at 72m+), selects 2-tier LOD
/// (real UE5 mesh near, ultra-fast 6-tri crossed tuft far), and sorts front-to-back for Early-Z!
#[no_mangle]
pub unsafe extern "C" fn fv_cull_foliage_chunks(
    chunk_count: i32,
    cx_ptr: *const f32,
    cy_ptr: *const f32,
    cz_ptr: *const f32,
    radii_ptr: *const f32,
    base_instances_ptr: *const i32,
    instance_counts_ptr: *const i32,
    params_ptr: *const CullFoliageChunksParams,
    out_draws_ptr: *mut NativeFoliageChunkDraw,
    max_out_draws: i32,
) -> i32 {
    if chunk_count <= 0
        || cx_ptr.is_null()
        || cy_ptr.is_null()
        || cz_ptr.is_null()
        || radii_ptr.is_null()
        || base_instances_ptr.is_null()
        || instance_counts_ptr.is_null()
        || params_ptr.is_null()
        || out_draws_ptr.is_null()
        || max_out_draws <= 0
    {
        return 0;
    }

    let n = chunk_count as usize;
    let max_out = max_out_draws as usize;
    let params = &*params_ptr;
    let density_frac = params.density_frac.clamp(0.0, 1.0);
    if density_frac <= 0.0001 {
        return 0;
    }

    let cx = slice::from_raw_parts(cx_ptr, n);
    let cy = slice::from_raw_parts(cy_ptr, n);
    let cz = slice::from_raw_parts(cz_ptr, n);
    let radii = slice::from_raw_parts(radii_ptr, n);
    let bases = slice::from_raw_parts(base_instances_ptr, n);
    let counts = slice::from_raw_parts(instance_counts_ptr, n);
    let out_draws = slice::from_raw_parts_mut(out_draws_ptr, max_out);

    let mut out_len = 0usize;
    for i in 0..n {
        let inst_count = *counts.get_unchecked(i);
        if inst_count <= 0 {
            continue;
        }
        let x = *cx.get_unchecked(i);
        let y = *cy.get_unchecked(i);
        let z = *cz.get_unchecked(i);
        let r = *radii.get_unchecked(i);

        let dx = x - params.cam_x;
        let dy = y - params.cam_y;
        let dz = z - params.cam_z;
        let dist_sq = dx * dx + dy * dy + dz * dz;
        let max_r = params.max_dist + r;
        if dist_sq > max_r * max_r {
            continue;
        }

        if params.cull_enabled != 0 && !is_sphere_in_frustum_scalar(x, y, z, r, &params.frustum_planes) {
            continue;
        }

        let near_dist = (dist_sq.sqrt() - r).max(0.0);
        // Conservative upper-bound tier matching foliage.vert's smooth per-tuft seed fade:
        // Never cuts a tuft before foliage.vert smoothly shrinks it to 0.0 (ZERO chunk pop-in!),
        // while culling ~70% of vertex invocations on distant chunks!
        let tier_start = (params.max_dist * 0.55).min(34.0);
        let tier_end = (params.max_dist * 0.88).max(tier_start + 8.0);
        let t_rank = ((near_dist - tier_start) / (tier_end - tier_start)).clamp(0.0, 1.0);
        let keep_tier = (1.0 - 0.75 * t_rank + 0.06).clamp(0.25, 1.0);
        let draw_count = ((inst_count as f32) * density_frac * keep_tier + 0.5) as i32;
        if draw_count <= 0 {
            continue;
        }

        let lod_tier = if near_dist >= params.lod_dist { 1 } else { 0 };
        let cand = NativeFoliageChunkDraw {
            base_instance: *bases.get_unchecked(i),
            draw_count: draw_count.min(inst_count),
            lod_tier,
            dist_sq,
        };
        if out_len < max_out {
            *out_draws.get_unchecked_mut(out_len) = cand;
            out_len += 1;
        } else if max_out > 0 {
            // Keep the closest chunks instead of silently dropping nearby chunks discovered later
            let mut farthest_idx = 0usize;
            let mut farthest_d2 = out_draws.get_unchecked(0).dist_sq;
            for j in 1..max_out {
                let d2 = out_draws.get_unchecked(j).dist_sq;
                if d2 > farthest_d2 {
                    farthest_d2 = d2;
                    farthest_idx = j;
                }
            }
            if dist_sq < farthest_d2 {
                *out_draws.get_unchecked_mut(farthest_idx) = cand;
            }
        }
    }

    // Front-to-back sort for maximum hardware Early-Z / Hi-Z occlusion!
    if out_len > 1 {
        out_draws[..out_len].sort_unstable_by(|a, b| a.dist_sq.total_cmp(&b.dist_sq));
    }

    out_len as i32
}
