// Shared by the app (window/tray icon) and build.rs (embedded .exe icon).
// Design: a blue rounded square with a white "Q" (a ring with a diagonal tail).

/// Renders the icon as straight (non-premultiplied) RGBA, `size` x `size`.
pub fn render_icon(size: u32) -> Vec<u8> {
    const SS: u32 = 4; // supersampling per axis
    let inside_rrect = |x: f32, y: f32, x0: f32, y0: f32, x1: f32, y1: f32, r: f32| -> bool {
        if x < x0 || x > x1 || y < y0 || y > y1 {
            return false;
        }
        let cx = x.clamp(x0 + r, x1 - r);
        let cy = y.clamp(y0 + r, y1 - r);
        (x - cx).powi(2) + (y - cy).powi(2) <= r * r
    };
    // distance from point to segment
    let seg_dist = |x: f32, y: f32, ax: f32, ay: f32, bx: f32, by: f32| -> f32 {
        let (dx, dy) = (bx - ax, by - ay);
        let t = (((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy)).clamp(0.0, 1.0);
        ((x - ax - t * dx).powi(2) + (y - ay - t * dy).powi(2)).sqrt()
    };
    let bg = (76.0f32, 139.0f32, 245.0f32);
    let mut out = vec![0u8; (size * size * 4) as usize];
    for py in 0..size {
        for px in 0..size {
            let (mut r, mut g, mut b, mut n) = (0.0f32, 0.0f32, 0.0f32, 0.0f32);
            for sy in 0..SS {
                for sx in 0..SS {
                    let x = (px as f32 + (sx as f32 + 0.5) / SS as f32) / size as f32;
                    let y = (py as f32 + (sy as f32 + 0.5) / SS as f32) / size as f32;
                    if !inside_rrect(x, y, 0.03, 0.03, 0.97, 0.97, 0.22) {
                        continue;
                    }
                    let d = ((x - 0.47).powi(2) + (y - 0.46).powi(2)).sqrt();
                    let ring = (0.165..=0.285).contains(&d);
                    let tail = seg_dist(x, y, 0.58, 0.58, 0.78, 0.78) <= 0.065;
                    let (cr, cg, cb) = if ring || tail {
                        (255.0, 255.0, 255.0)
                    } else {
                        bg
                    };
                    r += cr;
                    g += cg;
                    b += cb;
                    n += 1.0;
                }
            }
            if n > 0.0 {
                let i = ((py * size + px) * 4) as usize;
                out[i] = (r / n).round() as u8;
                out[i + 1] = (g / n).round() as u8;
                out[i + 2] = (b / n).round() as u8;
                out[i + 3] = (255.0 * n / (SS * SS) as f32).round() as u8;
            }
        }
    }
    out
}
