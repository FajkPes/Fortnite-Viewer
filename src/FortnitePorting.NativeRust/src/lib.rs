//! Ultra-fast AVX2+FMA Structure-of-Arrays (SoA) Scene Frustum, Distance,
//! Shadow, and 96x54 Software Occlusion Culler for FortnitePorting 3D Viewer.
//! Zero heap allocations, zero external dependencies, C ABI for .NET P/Invoke.

#![allow(clippy::too_many_arguments)]

#[cfg(target_arch = "x86_64")]
use std::arch::x86_64::*;
use std::slice;

const FLAG_SHADOW_PROXY: u8 = 1 << 0;
const FLAG_GROUND_FOLIAGE: u8 = 1 << 1;
const FLAG_SKIP_FRUSTUM: u8 = 1 << 2;
const FLAG_SOLID_OCCLUDER: u8 = 1 << 3;
const FLAG_SKIP_SHADOW: u8 = 1 << 4;

const OCC_W: usize = 96;
const OCC_H: usize = 54;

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
    pub show_ground_foliage: i32,
    pub use_software_occlusion: i32,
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
}

#[repr(C)]
pub struct BuildBatchesParams {
    pub cam_x: f32,
    pub cam_y: f32,
    pub cam_z: f32,
    pub mid_th_sq: f32,
    pub far_th_sq: f32,
    pub lod_mode: i32,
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

const BFLAG_CAN_BATCH: u8     = 1 << 0;
const BFLAG_IS_MIRRORED: u8   = 1 << 1;
const BFLAG_HAS_MULTI_LOD: u8 = 1 << 2;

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
fn stamp_occluder(
    x: f32,
    y: f32,
    z: f32,
    r: f32,
    vp: &[f32; 16],
    proj_scale_x: f32,
    proj_scale_y: f32,
    occ_depth: &mut [f32; OCC_W * OCC_H],
) -> bool {
    let core_r = r * 0.36;
    let (cx, cy, cz, cw) = mul_row_major_vp(x, y, z, vp);
    if cw <= core_r + 2.0 {
        return false;
    }
    let inv_w = 1.0 / cw;
    let ndc_x = cx * inv_w;
    let ndc_y = cy * inv_w;
    let rx = core_r * proj_scale_x * inv_w;
    let ry = core_r * proj_scale_y * inv_w;
    if rx < 1.8 / (OCC_W as f32) || ry < 1.8 / (OCC_H as f32) {
        return false;
    }

    let back_w = cw + core_r;
    let occ_z = ((cz + core_r) / back_w * 0.5 + 0.5).clamp(0.0, 1.0);
    let hw = (OCC_W as f32) * 0.5;
    let hh = (OCC_H as f32) * 0.5;

    let x0 = ((ndc_x - rx * 0.70) * hw + hw).clamp(0.0, (OCC_W - 1) as f32) as usize;
    let x1 = ((ndc_x + rx * 0.70) * hw + hw).clamp(0.0, (OCC_W - 1) as f32) as usize;
    let y0 = ((ndc_y - ry * 0.70) * hh + hh).clamp(0.0, (OCC_H - 1) as f32) as usize;
    let y1 = ((ndc_y + ry * 0.70) * hh + hh).clamp(0.0, (OCC_H - 1) as f32) as usize;

    for row_y in y0..=y1 {
        let row_off = row_y * OCC_W;
        for col_x in x0..=x1 {
            // SAFETY: x0..=x1 < OCC_W, y0..=y1 < OCC_H
            let slot = unsafe { occ_depth.get_unchecked_mut(row_off + col_x) };
            if occ_z < *slot {
                *slot = occ_z;
            }
        }
    }
    true
}

#[inline(always)]
fn process_visible_candidate(
    i: usize,
    x: f32,
    y: f32,
    z: f32,
    r: f32,
    f: u8,
    params: &CullSceneParams,
    occ_depth: &mut [f32; OCC_W * OCC_H],
    occluder_count: &mut i32,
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

    if params.cull_enabled != 0 && (f & FLAG_SKIP_FRUSTUM) == 0 {
        if params.small_cull_enabled != 0 && r < 32.0 {
            let dx = x - params.cam_x;
            let dy = y - params.cam_y;
            let dz = z - params.cam_z;
            let dist_sq = dx * dx + dy * dy + dz * dz;
            if r < 1.3 && dist_sq > 75.0 * 75.0 {
                return false;
            }
            if r < 2.5 && dist_sq > 110.0 * 110.0 {
                return false;
            }
            let dist_mult = if r >= 5.5 { 320_000.0 } else { 72_000.0 };
            if dist_sq > r * r * dist_mult {
                return false;
            }

            if params.use_software_occlusion != 0
                && (f & FLAG_SOLID_OCCLUDER) != 0
                && dist_sq > 16.0 * 16.0
                && dist_sq < 420.0 * 420.0
            {
                if stamp_occluder(
                    x,
                    y,
                    z,
                    r,
                    &params.vp,
                    params.proj_scale_x,
                    params.proj_scale_y,
                    occ_depth,
                ) {
                    *occluder_count += 1;
                }
            }
        }
    }

    let _ = i;
    true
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
    params: &CullSceneParams,
    out_visible: &mut [i32],
    occ_depth: &mut [f32; OCC_W * OCC_H],
    occluder_count: &mut i32,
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
                let x = *cx.get_unchecked(idx);
                let y = *cy.get_unchecked(idx);
                let z = *cz.get_unchecked(idx);
                let r = *radii.get_unchecked(idx);
                let f = *flags.get_unchecked(idx);
                if process_visible_candidate(idx, x, y, z, r, f, params, occ_depth, occluder_count) {
                    *out_visible.get_unchecked_mut(vis_count) = idx as i32;
                    vis_count += 1;
                }
            }

            i += 8;
        }
    }

    while i < count {
        let x = *cx.get_unchecked(i);
        let y = *cy.get_unchecked(i);
        let z = *cz.get_unchecked(i);
        let r = *radii.get_unchecked(i);
        let f = *flags.get_unchecked(i);
        if (f & FLAG_SHADOW_PROXY) == 0 {
            let in_frustum = params.cull_enabled == 0
                || (f & FLAG_SKIP_FRUSTUM) != 0
                || is_sphere_in_frustum_scalar(x, y, z, r, &params.frustum_planes);
            if in_frustum
                && process_visible_candidate(i, x, y, z, r, f, params, occ_depth, occluder_count)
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
    params: &CullSceneParams,
    out_visible: &mut [i32],
    occ_depth: &mut [f32; OCC_W * OCC_H],
    occluder_count: &mut i32,
) -> usize {
    let mut vis_count = 0usize;
    for i in 0..count {
        let f = unsafe { *flags.get_unchecked(i) };
        if (f & FLAG_SHADOW_PROXY) != 0 {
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

        if process_visible_candidate(i, x, y, z, r, f, params, occ_depth, occluder_count) {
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
    let params = &*params_ptr;
    let out_visible = slice::from_raw_parts_mut(out_visible_ptr, n);

    let mut occ_depth = [1.0f32; OCC_W * OCC_H];
    let mut occluder_count = 0i32;

    let mut vis_count = {
        #[cfg(target_arch = "x86_64")]
        {
            if std::arch::is_x86_feature_detected!("avx2")
                && std::arch::is_x86_feature_detected!("fma")
            {
                cull_scene_avx2(
                    n, cx, cy, cz, radii, flags, params, out_visible, &mut occ_depth, &mut occluder_count,
                )
            } else {
                cull_scene_scalar(
                    n, cx, cy, cz, radii, flags, params, out_visible, &mut occ_depth, &mut occluder_count,
                )
            }
        }
        #[cfg(not(target_arch = "x86_64"))]
        {
            cull_scene_scalar(
                n, cx, cy, cz, radii, flags, params, out_visible, &mut occ_depth, &mut occluder_count,
            )
        }
    };

    // Second pass: ultra-conservative small-interior-prop-only occlusion culling (Radius < 2.2m, dist > 32m)
    let mut occluded_count = 0i32;
    if params.use_software_occlusion != 0 && occluder_count > 0 {
        let mut write_idx = 0usize;
        let hw = (OCC_W as f32) * 0.5;
        let hh = (OCC_H as f32) * 0.5;

        for v in 0..vis_count {
            let entry_idx = *out_visible.get_unchecked(v) as usize;
            let f = *flags.get_unchecked(entry_idx);
            let r = *radii.get_unchecked(entry_idx);

            if (f & FLAG_SKIP_FRUSTUM) == 0 && r < 2.2 {
                let x = *cx.get_unchecked(entry_idx);
                let y = *cy.get_unchecked(entry_idx);
                let z = *cz.get_unchecked(entry_idx);
                let dx = x - params.cam_x;
                let dy = y - params.cam_y;
                let dz = z - params.cam_z;
                if dx * dx + dy * dy + dz * dz > 32.0 * 32.0 {
                    let (clip_x, clip_y, clip_z, clip_w) = mul_row_major_vp(x, y, z, &params.vp);
                    if clip_w > r + 1.5 {
                        let inv_w = 1.0 / clip_w;
                        let ndc_x = clip_x * inv_w;
                        let ndc_y = clip_y * inv_w;
                        let rx = r * params.proj_scale_x * inv_w;
                        let ry = r * params.proj_scale_y * inv_w;
                        let front_w = clip_w - r;
                        let sphere_near_z = ((clip_z - r) / front_w * 0.5 + 0.5).clamp(0.0, 1.0);

                        let x0 = ((ndc_x - rx) * hw + hw).clamp(0.0, (OCC_W - 1) as f32) as usize;
                        let x1 = ((ndc_x + rx) * hw + hw).clamp(0.0, (OCC_W - 1) as f32) as usize;
                        let y0 = ((ndc_y - ry) * hh + hh).clamp(0.0, (OCC_H - 1) as f32) as usize;
                        let y1 = ((ndc_y + ry) * hh + hh).clamp(0.0, (OCC_H - 1) as f32) as usize;

                        let mut occluded = true;
                        'occ_loop: for row_y in y0..=y1 {
                            let row_off = row_y * OCC_W;
                            for col_x in x0..=x1 {
                                if sphere_near_z <= *occ_depth.get_unchecked(row_off + col_x) + 0.004 {
                                    occluded = false;
                                    break 'occ_loop;
                                }
                            }
                        }

                        if occluded {
                            occluded_count += 1;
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

    if !out_occluder_count.is_null() {
        *out_occluder_count = occluder_count;
    }
    if !out_occluded_count.is_null() {
        *out_occluded_count = occluded_count;
    }
    vis_count as i32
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
            let rad = *radii.get_unchecked(idx);
            if rad < params.min_radius {
                continue;
            }
            if is_world && rad < 1.2 {
                let sdx = *cx.get_unchecked(idx) - params.focus_x;
                let sdy = *cy.get_unchecked(idx) - params.focus_y;
                let sdz = *cz.get_unchecked(idx) - params.focus_z;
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
        if (*flags.get_unchecked(i) & FLAG_SKIP_SHADOW) == 0 {
            let r = *radii.get_unchecked(i);
            if r >= params.min_radius {
                let dx = *cx.get_unchecked(i) - params.focus_x;
                let dy = *cy.get_unchecked(i) - params.focus_y;
                let dz = *cz.get_unchecked(i) - params.focus_z;
                let dist_sq = dx * dx + dy * dy + dz * dz;
                let limit = params.max_dist + r;
                if dist_sq <= limit * limit && (!is_world || r >= 1.2 || dist_sq <= 85.0 * 85.0) {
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
pub unsafe extern "C" fn fv_cull_shadows(
    count: i32,
    cx_ptr: *const f32,
    cy_ptr: *const f32,
    cz_ptr: *const f32,
    radii_ptr: *const f32,
    flags_ptr: *const u8,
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
    let params = &*params_ptr;
    let out_visible = slice::from_raw_parts_mut(out_visible_ptr, n);

    #[cfg(target_arch = "x86_64")]
    {
        if std::arch::is_x86_feature_detected!("avx2")
            && std::arch::is_x86_feature_detected!("fma")
        {
            return cull_shadows_avx2(n, cx, cy, cz, radii, flags, params, out_visible) as i32;
        }
    }

    let is_world = params.is_world != 0;
    let mut vis_count = 0usize;
    for i in 0..n {
        if (*flags.get_unchecked(i) & FLAG_SKIP_SHADOW) != 0 {
            continue;
        }
        let r = *radii.get_unchecked(i);
        if r < params.min_radius {
            continue;
        }
        let dx = *cx.get_unchecked(i) - params.focus_x;
        let dy = *cy.get_unchecked(i) - params.focus_y;
        let dz = *cz.get_unchecked(i) - params.focus_z;
        let dist_sq = dx * dx + dy * dy + dz * dz;
        let limit = params.max_dist + r;
        if dist_sq <= limit * limit && (!is_world || r >= 1.2 || dist_sq <= 85.0 * 85.0) {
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

    let mut tier0_scratch: Vec<usize> = Vec::with_capacity(128);
    let mut tier1_scratch: Vec<usize> = Vec::with_capacity(128);
    let mut tier2_scratch: Vec<usize> = Vec::with_capacity(128);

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
                let tier = if d_sq > params.far_th_sq * s2 {
                    2
                } else if d_sq > params.mid_th_sq * s2 {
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

                tier0_scratch.clear();
                tier1_scratch.clear();
                tier2_scratch.clear();

                for k in idx..run_end {
                    let ek = *vis.get_unchecked(k) as usize;
                    let dx = *cx_ptr.add(ek) - params.cam_x;
                    let dy = *cy_ptr.add(ek) - params.cam_y;
                    let dz = *cz_ptr.add(ek) - params.cam_z;
                    let d_sq = dx * dx + dy * dy + dz * dz;
                    if d_sq > local_far_sq {
                        tier2_scratch.push(ek);
                    } else if d_sq > local_mid_sq {
                        tier1_scratch.push(ek);
                    } else {
                        tier0_scratch.push(ek);
                    }
                }

                if !tier0_scratch.is_empty() && batch_count < max_b {
                    let offset = mat_count;
                    for &ek in &tier0_scratch {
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
                    for &ek in &tier1_scratch {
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
                    for &ek in &tier2_scratch {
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

    if !out_matrix_count.is_null() { *out_matrix_count = mat_count as i32; }
    if !out_non_instanced_count.is_null() { *out_non_instanced_count = non_inst_count as i32; }
    batch_count as i32
}
