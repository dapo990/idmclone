use crate::models::DownloadCategory;
use eframe::egui::{self, Color32, CornerRadius, Mesh, Pos2, Rect, Shape, Stroke, Vec2};

#[derive(Clone, Copy)]
pub enum ToolbarIcon {
    AddUrl,
    Resume,
    Stop,
    StopAll,
    Delete,
    DelCompleted,
    Options,
    Scheduler,
    StartQueue,
    StopQueue,
    Theme,
    Language,
}

#[derive(Clone, Copy)]
pub enum TreeFolderIcon {
    AllDownloads,
    Unfinished,
    Finished,
    QueuesRoot,
    QueueChild,
}

fn with_alpha(c: Color32, opacity: f32) -> Color32 {
    if opacity >= 0.999 {
        return c;
    }
    let [r, g, b, a] = c.to_srgba_unmultiplied();
    Color32::from_rgba_unmultiplied(r, g, b, ((a as f32) * opacity.clamp(0.0, 1.0)) as u8)
}

fn lerp_color(a: Color32, b: Color32, t: f32) -> Color32 {
    let t = t.clamp(0.0, 1.0);
    let [ar, ag, ab, aa] = a.to_srgba_unmultiplied();
    let [br, bg, bb, ba] = b.to_srgba_unmultiplied();
    let mix = |x: u8, y: u8| ((x as f32) + ((y as f32) - (x as f32)) * t).round() as u8;
    Color32::from_rgba_unmultiplied(mix(ar, br), mix(ag, bg), mix(ab, bb), mix(aa, ba))
}

fn paint_glossy_disc(
    p: &egui::Painter,
    center: Pos2,
    radius: f32,
    top: Color32,
    mid: Color32,
    bot: Color32,
    border: Stroke,
    opacity: f32,
) {
    let n = 28usize;
    let mut mesh = Mesh::default();
    let y_min = center.y - radius;
    let y_span = (radius * 2.0).max(1.0);
    let color_at_y = |y: f32| -> Color32 {
        let t = ((y - y_min) / y_span).clamp(0.0, 1.0);
        let c = if t < 0.5 {
            lerp_color(top, mid, t * 2.0)
        } else {
            lerp_color(mid, bot, (t - 0.5) * 2.0)
        };
        with_alpha(c, opacity)
    };

    let c_idx = mesh.vertices.len() as u32;
    mesh.colored_vertex(center, color_at_y(center.y));
    let mut ring = Vec::with_capacity(n);
    for i in 0..=n {
        let ang = (i as f32 / n as f32) * std::f32::consts::TAU;
        let pt = Pos2::new(center.x + ang.cos() * radius, center.y + ang.sin() * radius);
        mesh.colored_vertex(pt, color_at_y(pt.y));
        if i < n {
            ring.push(pt);
        }
    }
    for i in 0..(n as u32) {
        mesh.add_triangle(c_idx, c_idx + 1 + i, c_idx + 2 + i);
    }
    p.add(Shape::mesh(mesh));

    // Upper glass dome highlight
    let mut dome = Mesh::default();
    let dome_c = Pos2::new(center.x, center.y - radius * 0.36);
    let rx = radius * 0.72;
    let ry = radius * 0.42;
    let d0 = dome.vertices.len() as u32;
    dome.colored_vertex(dome_c, with_alpha(Color32::from_rgba_unmultiplied(255, 255, 255, 130), opacity));
    for i in 0..=20 {
        let ang = (i as f32 / 20.0) * std::f32::consts::TAU;
        let pt = Pos2::new(dome_c.x + ang.cos() * rx, dome_c.y + ang.sin() * ry);
        let a = if pt.y < dome_c.y { 145 } else { 18 };
        dome.colored_vertex(pt, with_alpha(Color32::from_rgba_unmultiplied(255, 255, 255, a), opacity));
    }
    for i in 0..20u32 {
        dome.add_triangle(d0, d0 + 1 + i, d0 + 2 + i);
    }
    p.add(Shape::mesh(dome));

    p.add(Shape::closed_line(ring, Stroke::new(border.width, with_alpha(border.color, opacity))));
}

fn paint_gear(
    p: &egui::Painter,
    center: Pos2,
    outer_r: f32,
    inner_r: f32,
    hole_r: f32,
    teeth: usize,
    top: Color32,
    bot: Color32,
    border: Stroke,
    hole_bg: Color32,
    opacity: f32,
) {
    let steps = teeth * 4;
    let mut pts = Vec::with_capacity(steps);
    for i in 0..steps {
        let ang = (i as f32 / steps as f32) * std::f32::consts::TAU;
        let rad = if (i % 4 == 0) || (i % 4 == 1) { outer_r } else { inner_r };
        pts.push(Pos2::new(center.x + ang.cos() * rad, center.y + ang.sin() * rad));
    }
    let y_min = center.y - outer_r;
    let y_span = (outer_r * 2.0).max(1.0);
    let mut mesh = Mesh::default();
    let c0 = mesh.vertices.len() as u32;
    mesh.colored_vertex(center, with_alpha(lerp_color(top, bot, 0.5), opacity));
    for &pt in &pts {
        let t = ((pt.y - y_min) / y_span).clamp(0.0, 1.0);
        mesh.colored_vertex(pt, with_alpha(lerp_color(top, bot, t), opacity));
    }
    let n = pts.len() as u32;
    for i in 0..n {
        mesh.add_triangle(c0, c0 + 1 + i, c0 + 1 + ((i + 1) % n));
    }
    p.add(Shape::mesh(mesh));
    p.add(Shape::closed_line(pts, Stroke::new(border.width, with_alpha(border.color, opacity))));
    p.circle(
        center,
        hole_r,
        with_alpha(hole_bg, opacity),
        Stroke::new(0.95_f32, with_alpha(border.color, opacity)),
    );
}

fn paint_folded_doc(p: &egui::Painter, rect: Rect, stroke_col: Color32, opacity: f32) {
    let fold = (rect.width() * 0.28).min(5.5);
    let pts = vec![
        rect.left_top(),
        Pos2::new(rect.max.x - fold, rect.min.y),
        Pos2::new(rect.max.x, rect.min.y + fold),
        rect.right_bottom(),
        rect.left_bottom(),
    ];
    p.add(Shape::convex_polygon(
        pts,
        with_alpha(Color32::from_rgb(252, 253, 255), opacity),
        Stroke::new(1.05_f32, with_alpha(stroke_col, opacity)),
    ));
    let ear = vec![
        Pos2::new(rect.max.x - fold, rect.min.y),
        Pos2::new(rect.max.x - fold, rect.min.y + fold),
        Pos2::new(rect.max.x, rect.min.y + fold),
    ];
    p.add(Shape::convex_polygon(
        ear,
        with_alpha(Color32::from_rgb(206, 218, 234), opacity),
        Stroke::new(0.9_f32, with_alpha(stroke_col, opacity)),
    ));
}

pub fn paint_toolbar_icon(painter: &egui::Painter, rect: Rect, icon: ToolbarIcon, dark: bool, opacity: f32) {
    let c = rect.center();
    let s = rect.width().min(rect.height());
    let r = s * 0.44;
    let a = |col: Color32| with_alpha(col, opacity);

    match icon {
        ToolbarIcon::AddUrl => {
            // 12-vertex beveled 3D Emerald Plus Cross
            let arm = r * 0.36;
            let ext = r * 0.94;
            let pts = [
                Pos2::new(c.x - arm, c.y - ext),
                Pos2::new(c.x + arm, c.y - ext),
                Pos2::new(c.x + arm, c.y - arm),
                Pos2::new(c.x + ext, c.y - arm),
                Pos2::new(c.x + ext, c.y + arm),
                Pos2::new(c.x + arm, c.y + arm),
                Pos2::new(c.x + arm, c.y + ext),
                Pos2::new(c.x - arm, c.y + ext),
                Pos2::new(c.x - arm, c.y + arm),
                Pos2::new(c.x - ext, c.y + arm),
                Pos2::new(c.x - ext, c.y - arm),
                Pos2::new(c.x - arm, c.y - arm),
            ];
            let top = Color32::from_rgb(0x9E, 0xF2, 0x72);
            let bot = Color32::from_rgb(0x16, 0x8B, 0x2E);
            let mut mesh = Mesh::default();
            let c0 = mesh.vertices.len() as u32;
            mesh.colored_vertex(c, a(Color32::from_rgb(0x2C, 0xB6, 0x44)));
            for pt in &pts {
                let t = ((pt.y - (c.y - ext)) / (ext * 2.0)).clamp(0.0, 1.0);
                mesh.colored_vertex(*pt, a(lerp_color(top, bot, t)));
            }
            for i in 0..12u32 {
                mesh.add_triangle(c0, c0 + 1 + i, c0 + 1 + ((i + 1) % 12));
            }
            painter.add(Shape::mesh(mesh));
            painter.rect_filled(
                Rect::from_min_max(Pos2::new(c.x - arm + 1.0, c.y - ext + 1.0), Pos2::new(c.x + arm - 1.0, c.y - 1.0)),
                0.5,
                a(Color32::from_rgba_unmultiplied(255, 255, 255, 95)),
            );
            painter.rect_filled(
                Rect::from_min_max(Pos2::new(c.x - ext + 1.0, c.y - arm + 1.0), Pos2::new(c.x + ext - 1.0, c.y)),
                0.5,
                a(Color32::from_rgba_unmultiplied(255, 255, 255, 80)),
            );
            painter.add(Shape::closed_line(pts.to_vec(), Stroke::new(1.15_f32, a(Color32::from_rgb(0x10, 0x66, 0x20)))));
        }
        ToolbarIcon::Resume => {
            paint_glossy_disc(
                painter,
                c,
                r * 0.94,
                Color32::from_rgb(0x9E, 0xF2, 0x72),
                Color32::from_rgb(0x2C, 0xB6, 0x44),
                Color32::from_rgb(0x16, 0x8B, 0x2E),
                Stroke::new(1.15_f32, Color32::from_rgb(0x10, 0x66, 0x20)),
                opacity,
            );
            let tri = vec![
                Pos2::new(c.x - r * 0.28, c.y - r * 0.46),
                Pos2::new(c.x + r * 0.50, c.y),
                Pos2::new(c.x - r * 0.28, c.y + r * 0.46),
            ];
            painter.add(Shape::convex_polygon(
                tri,
                a(Color32::WHITE),
                Stroke::new(0.7_f32, a(Color32::from_rgb(0x10, 0x66, 0x20))),
            ));
        }
        ToolbarIcon::Stop => {
            paint_glossy_disc(
                painter,
                c,
                r * 0.94,
                Color32::from_rgb(0xFF, 0x8A, 0x8A),
                Color32::from_rgb(0xE2, 0x2E, 0x2E),
                Color32::from_rgb(0x9F, 0x14, 0x14),
                Stroke::new(1.15_f32, Color32::from_rgb(0x7A, 0x0F, 0x0F)),
                opacity,
            );
            let sq = Rect::from_center_size(c, Vec2::splat(r * 0.76));
            painter.rect_filled(sq, CornerRadius::same(1), a(Color32::WHITE));
            painter.rect_stroke(sq, CornerRadius::same(1), Stroke::new(0.6_f32, a(Color32::from_rgb(0x7A, 0x0F, 0x0F))), egui::StrokeKind::Outside);
        }
        ToolbarIcon::StopAll => {
            let c1 = Pos2::new(c.x - r * 0.28, c.y - r * 0.24);
            let c2 = Pos2::new(c.x + r * 0.26, c.y + r * 0.24);
            let sr = r * 0.68;
            for center_pt in [c1, c2] {
                paint_glossy_disc(
                    painter,
                    center_pt,
                    sr,
                    Color32::from_rgb(0xFF, 0x8A, 0x8A),
                    Color32::from_rgb(0xE2, 0x2E, 0x2E),
                    Color32::from_rgb(0x9F, 0x14, 0x14),
                    Stroke::new(1.05_f32, Color32::from_rgb(0x7A, 0x0F, 0x0F)),
                    opacity,
                );
                painter.rect_filled(Rect::from_center_size(center_pt, Vec2::splat(sr * 0.72)), CornerRadius::same(1), a(Color32::WHITE));
            }
        }
        ToolbarIcon::Delete => {
            // Beveled 12-vertex 3D Crimson X polygon
            let w_arm = r * 0.24;
            let len = r * 0.68;
            // Build rotated plus by 45 degrees
            let raw = [
                (-w_arm, -len - w_arm),
                (w_arm, -len - w_arm),
                (w_arm, -w_arm),
                (len + w_arm, -w_arm),
                (len + w_arm, w_arm),
                (w_arm, w_arm),
                (w_arm, len + w_arm),
                (-w_arm, len + w_arm),
                (-w_arm, w_arm),
                (-len - w_arm, w_arm),
                (-len - w_arm, -w_arm),
                (-w_arm, -w_arm),
            ];
            let k = std::f32::consts::FRAC_1_SQRT_2;
            let pts: Vec<Pos2> = raw
                .iter()
                .map(|&(x, y)| Pos2::new(c.x + (x - y) * k, c.y + (x + y) * k))
                .collect();
            let top = Color32::from_rgb(0xFF, 0x8A, 0x8A);
            let bot = Color32::from_rgb(0x9F, 0x14, 0x14);
            let mut mesh = Mesh::default();
            let c0 = mesh.vertices.len() as u32;
            mesh.colored_vertex(c, a(Color32::from_rgb(0xE2, 0x2E, 0x2E)));
            for pt in &pts {
                let t = ((pt.y - (c.y - r)) / (r * 2.0)).clamp(0.0, 1.0);
                mesh.colored_vertex(*pt, a(lerp_color(top, bot, t)));
            }
            for i in 0..12u32 {
                mesh.add_triangle(c0, c0 + 1 + i, c0 + 1 + ((i + 1) % 12));
            }
            painter.add(Shape::mesh(mesh));
            painter.add(Shape::closed_line(pts, Stroke::new(1.1_f32, a(Color32::from_rgb(0x7A, 0x0F, 0x0F)))));
        }
        ToolbarIcon::DelCompleted => {
            let doc = Rect::from_center_size(Pos2::new(c.x - r * 0.18, c.y - r * 0.04), Vec2::new(r * 1.24, r * 1.66));
            paint_folded_doc(painter, doc, Color32::from_rgb(0x64, 0x74, 0x8B), opacity);
            let line_st = Stroke::new(1.3_f32, a(Color32::from_rgb(0x3B, 0x82, 0xF6)));
            for (i, w_fac) in [(0, 0.65_f32), (1, 0.65_f32), (2, 0.42_f32)] {
                let y = doc.min.y + doc.height() * (0.38 + i as f32 * 0.17);
                painter.line_segment([Pos2::new(doc.min.x + 3.0, y), Pos2::new(doc.min.x + 3.0 + doc.width() * w_fac, y)], line_st);
            }
            let badge = Pos2::new(c.x + r * 0.44, c.y + r * 0.44);
            paint_glossy_disc(
                painter,
                badge,
                r * 0.50,
                Color32::from_rgb(0x9E, 0xF2, 0x72),
                Color32::from_rgb(0x2C, 0xB6, 0x44),
                Color32::from_rgb(0x16, 0x8B, 0x2E),
                Stroke::new(1.0_f32, Color32::from_rgb(0x10, 0x66, 0x20)),
                opacity,
            );
            let chk = Stroke::new(1.9_f32, a(Color32::WHITE));
            painter.line_segment([Pos2::new(badge.x - 3.6, badge.y + 0.2), Pos2::new(badge.x - 0.8, badge.y + 3.0)], chk);
            painter.line_segment([Pos2::new(badge.x - 0.8, badge.y + 3.0), Pos2::new(badge.x + 4.0, badge.y - 2.6)], chk);
        }
        ToolbarIcon::Options => {
            let hole_bg = if dark { Color32::from_rgb(0x25, 0x25, 0x27) } else { Color32::from_rgb(0xED, 0xF3, 0xFB) };
            paint_gear(
                painter,
                Pos2::new(c.x - r * 0.22, c.y - r * 0.18),
                r * 0.72,
                r * 0.54,
                r * 0.24,
                10,
                Color32::from_rgb(0x8F, 0xD3, 0xFF),
                Color32::from_rgb(0x14, 0x53, 0xA8),
                Stroke::new(1.0_f32, Color32::from_rgb(0x14, 0x4A, 0x8E)),
                hole_bg,
                opacity,
            );
            paint_gear(
                painter,
                Pos2::new(c.x + r * 0.44, c.y + r * 0.42),
                r * 0.48,
                r * 0.35,
                r * 0.15,
                8,
                Color32::from_rgb(0xFF, 0xFF, 0xFF),
                Color32::from_rgb(0x7A, 0x88, 0x9C),
                Stroke::new(0.95_f32, Color32::from_rgb(0x47, 0x55, 0x69)),
                hole_bg,
                opacity,
            );
        }
        ToolbarIcon::Scheduler => {
            paint_glossy_disc(
                painter,
                c,
                r * 0.92,
                Color32::from_rgb(0x8F, 0xD3, 0xFF),
                Color32::from_rgb(0x2E, 0x86, 0xE5),
                Color32::from_rgb(0x14, 0x53, 0xA8),
                Stroke::new(1.1_f32, Color32::from_rgb(0x14, 0x4A, 0x8E)),
                opacity,
            );
            painter.circle(c, r * 0.70, a(Color32::WHITE), Stroke::new(0.8_f32, a(Color32::from_rgb(0x94, 0xA3, 0xB8))));
            painter.line_segment([c, Pos2::new(c.x, c.y - r * 0.48)], Stroke::new(1.9_f32, a(Color32::from_rgb(0xDC, 0x26, 0x26))));
            painter.line_segment([c, Pos2::new(c.x + r * 0.38, c.y + r * 0.18)], Stroke::new(1.9_f32, a(Color32::from_rgb(0xDC, 0x26, 0x26))));
            painter.circle_filled(c, 1.8, a(Color32::from_rgb(0x1E, 0x29, 0x3B)));
        }
        ToolbarIcon::StartQueue => {
            let doc = Rect::from_center_size(Pos2::new(c.x - r * 0.20, c.y - r * 0.04), Vec2::new(r * 1.18, r * 1.62));
            painter.rect_filled(doc, CornerRadius::same(1), a(Color32::WHITE));
            painter.rect_stroke(doc, CornerRadius::same(1), Stroke::new(1.05_f32, a(Color32::from_rgb(0x47, 0x55, 0x69))), egui::StrokeKind::Outside);
            let st = Stroke::new(1.4_f32, a(Color32::from_rgb(0x25, 0x63, 0xEB)));
            for (i, wf) in [(0, 0.65_f32), (1, 0.65), (2, 0.45), (3, 0.40)] {
                let y = doc.min.y + doc.height() * (0.24 + i as f32 * 0.18);
                painter.line_segment([Pos2::new(doc.min.x + 2.8, y), Pos2::new(doc.min.x + 2.8 + doc.width() * wf, y)], st);
            }
            let badge = Pos2::new(c.x + r * 0.44, c.y + r * 0.44);
            paint_glossy_disc(
                painter,
                badge,
                r * 0.50,
                Color32::from_rgb(0x9E, 0xF2, 0x72),
                Color32::from_rgb(0x2C, 0xB6, 0x44),
                Color32::from_rgb(0x16, 0x8B, 0x2E),
                Stroke::new(1.0_f32, Color32::from_rgb(0x10, 0x66, 0x20)),
                opacity,
            );
            let tri = vec![
                Pos2::new(badge.x - 1.8, badge.y - 3.4),
                Pos2::new(badge.x + 3.8, badge.y),
                Pos2::new(badge.x - 1.8, badge.y + 3.4),
            ];
            painter.add(Shape::convex_polygon(tri, a(Color32::WHITE), Stroke::NONE));
        }
        ToolbarIcon::StopQueue => {
            let doc = Rect::from_center_size(Pos2::new(c.x - r * 0.20, c.y - r * 0.04), Vec2::new(r * 1.18, r * 1.62));
            painter.rect_filled(doc, CornerRadius::same(1), a(Color32::WHITE));
            painter.rect_stroke(doc, CornerRadius::same(1), Stroke::new(1.05_f32, a(Color32::from_rgb(0x47, 0x55, 0x69))), egui::StrokeKind::Outside);
            let st = Stroke::new(1.4_f32, a(Color32::from_rgb(0x64, 0x74, 0x8B)));
            for (i, wf) in [(0, 0.65_f32), (1, 0.65), (2, 0.45), (3, 0.40)] {
                let y = doc.min.y + doc.height() * (0.24 + i as f32 * 0.18);
                painter.line_segment([Pos2::new(doc.min.x + 2.8, y), Pos2::new(doc.min.x + 2.8 + doc.width() * wf, y)], st);
            }
            let badge = Pos2::new(c.x + r * 0.44, c.y + r * 0.44);
            paint_glossy_disc(
                painter,
                badge,
                r * 0.50,
                Color32::from_rgb(0xFF, 0x8A, 0x8A),
                Color32::from_rgb(0xE2, 0x2E, 0x2E),
                Color32::from_rgb(0x9F, 0x14, 0x14),
                Stroke::new(1.0_f32, Color32::from_rgb(0x7A, 0x0F, 0x0F)),
                opacity,
            );
            painter.rect_filled(Rect::from_center_size(badge, Vec2::splat(r * 0.42)), CornerRadius::same(1), a(Color32::WHITE));
        }
        ToolbarIcon::Theme => {
            let _ = dark;
            let co = Pos2::new(c.x - r * 0.05, c.y + r * 0.05);
            let ro = r * 0.84;
            let ci = Pos2::new(c.x + r * 0.32, c.y - r * 0.22);
            let ri = r * 0.72;
            let d = ci - co;
            let dist = d.length().max(0.001);
            let phi = d.y.atan2(d.x);
            let cos_a = ((ro * ro + dist * dist - ri * ri) / (2.0 * ro * dist)).clamp(-0.98, 0.98);
            let alpha = cos_a.acos();
            let steps = 28usize;

            let a_start = phi + alpha;
            let a_sweep = std::f32::consts::TAU - 2.0 * alpha;
            let h0 = Pos2::new(co.x + ro * a_start.cos(), co.y + ro * a_start.sin());
            let h1 = Pos2::new(co.x + ro * (a_start + a_sweep).cos(), co.y + ro * (a_start + a_sweep).sin());
            let b0 = (h0 - ci).y.atan2((h0 - ci).x);
            let mut b_sweep = (h1 - ci).y.atan2((h1 - ci).x) - b0;
            while b_sweep > std::f32::consts::PI {
                b_sweep -= std::f32::consts::TAU;
            }
            while b_sweep < -std::f32::consts::PI {
                b_sweep += std::f32::consts::TAU;
            }
            let mid_b = b0 + 0.5 * b_sweep;
            let mid_pt = Pos2::new(ci.x + ri * mid_b.cos(), ci.y + ri * mid_b.sin());
            if (mid_pt - co).length() > ro {
                if b_sweep > 0.0 {
                    b_sweep -= std::f32::consts::TAU;
                } else {
                    b_sweep += std::f32::consts::TAU;
                }
            }

            let y_min = co.y - ro;
            let y_span = (2.0 * ro).max(1.0);
            let moon_col = |pt: Pos2| -> Color32 {
                let t = ((pt.y - y_min) / y_span).clamp(0.0, 1.0);
                let (cr, cg, cb) = if t < 0.5 {
                    let u = t * 2.0;
                    (
                        (0x98 as f32 * (1.0 - u) + 0x2E as f32 * u) as u8,
                        (0xD8 as f32 * (1.0 - u) + 0x86 as f32 * u) as u8,
                        (0xFF as f32 * (1.0 - u) + 0xE5 as f32 * u) as u8,
                    )
                } else {
                    let u = (t - 0.5) * 2.0;
                    (
                        (0x2E as f32 * (1.0 - u) + 0x14 as f32 * u) as u8,
                        (0x86 as f32 * (1.0 - u) + 0x53 as f32 * u) as u8,
                        (0xE5 as f32 * (1.0 - u) + 0xA8 as f32 * u) as u8,
                    )
                };
                a(Color32::from_rgb(cr, cg, cb))
            };

            let mut mesh = egui::Mesh::default();
            let mut outer_pts = Vec::with_capacity(steps + 1);
            let mut inner_pts = Vec::with_capacity(steps + 1);
            for k in 0..=steps {
                let u = k as f32 / steps as f32;
                let ao = a_start + u * a_sweep;
                let bi = b0 + u * b_sweep;
                let po = Pos2::new(co.x + ro * ao.cos(), co.y + ro * ao.sin());
                let pi = Pos2::new(ci.x + ri * bi.cos(), ci.y + ri * bi.sin());
                outer_pts.push(po);
                inner_pts.push(pi);
                mesh.colored_vertex(po, moon_col(po));
                mesh.colored_vertex(pi, moon_col(pi));
            }
            for k in 0..(steps as u32) {
                let base = k * 2;
                mesh.add_triangle(base, base + 1, base + 2);
                mesh.add_triangle(base + 1, base + 3, base + 2);
            }
            painter.add(egui::Shape::mesh(mesh));

            let mut outline = outer_pts;
            for pt in inner_pts.into_iter().rev().skip(1) {
                outline.push(pt);
            }
            if outline.len() > 2 {
                outline.pop();
            }
            painter.add(egui::Shape::closed_line(outline, Stroke::new(1.1_f32, a(Color32::from_rgb(0x14, 0x4A, 0x8E)))));

            let sc = Pos2::new(c.x + r * 0.36, c.y - r * 0.30);
            let sr_out = r * 0.27;
            let sr_in = r * 0.115;
            let mut star = Vec::with_capacity(10);
            for i in 0..10 {
                let ang = -std::f32::consts::FRAC_PI_2 + i as f32 * std::f32::consts::PI / 5.0;
                let rad = if i % 2 == 0 { sr_out } else { sr_in };
                star.push(Pos2::new(sc.x + rad * ang.cos(), sc.y + rad * ang.sin()));
            }
            let star_fill = a(Color32::from_rgb(0xFB, 0xC6, 0x38));
            let mut smesh = egui::Mesh::default();
            smesh.colored_vertex(sc, a(Color32::from_rgb(0xFF, 0xE6, 0x80)));
            for &pt in &star {
                smesh.colored_vertex(pt, star_fill);
            }
            for i in 0..10u32 {
                let next = if i == 9 { 1 } else { i + 2 };
                smesh.add_triangle(0, i + 1, next);
            }
            painter.add(egui::Shape::mesh(smesh));
            painter.add(egui::Shape::closed_line(star, Stroke::new(0.85_f32, a(Color32::from_rgb(0xB8, 0x7D, 0x0E)))));
        }
        ToolbarIcon::Language => {
            paint_glossy_disc(
                painter,
                c,
                r * 0.90,
                Color32::from_rgb(0x8F, 0xD3, 0xFF),
                Color32::from_rgb(0x2E, 0x86, 0xE5),
                Color32::from_rgb(0x14, 0x53, 0xA8),
                Stroke::new(1.1_f32, Color32::from_rgb(0x14, 0x4A, 0x8E)),
                opacity,
            );
            painter.circle_filled(Pos2::new(c.x - r * 0.26, c.y - r * 0.16), r * 0.28, a(Color32::from_rgb(0x4A, 0xDE, 0x80)));
            painter.circle_filled(Pos2::new(c.x + r * 0.26, c.y + r * 0.18), r * 0.25, a(Color32::from_rgb(0x4A, 0xDE, 0x80)));
            let grid_st = Stroke::new(0.9_f32, a(Color32::from_rgba_unmultiplied(216, 238, 255, 210)));
            painter.line_segment([Pos2::new(c.x - r * 0.86, c.y), Pos2::new(c.x + r * 0.86, c.y)], grid_st);
            painter.line_segment([Pos2::new(c.x, c.y - r * 0.86), Pos2::new(c.x, c.y + r * 0.86)], grid_st);
        }
    }
}

pub fn paint_category_icon(painter: &egui::Painter, rect: Rect, cat: DownloadCategory) {
    let min = rect.min;
    let w = rect.width();
    let h = rect.height();
    match cat {
        DownloadCategory::Compressed => {
            // 3 stacked WinRAR books (purple, blue, green) + white page edges + golden belt & buckle
            let books = [
                (0.06, Color32::from_rgb(174, 72, 198), Color32::from_rgb(82, 26, 100)),
                (0.36, Color32::from_rgb(56, 132, 236), Color32::from_rgb(20, 62, 138)),
                (0.66, Color32::from_rgb(44, 175, 98), Color32::from_rgb(14, 92, 48)),
            ];
            for (yf, fill, border) in books {
                let br = Rect::from_min_size(min + Vec2::new(1.2, h * yf), Vec2::new(w - 2.4, h * 0.27));
                painter.rect_filled(br, CornerRadius::same(1), fill);
                painter.rect_stroke(br, CornerRadius::same(1), Stroke::new(0.75_f32, border), egui::StrokeKind::Inside);
                painter.rect_filled(
                    Rect::from_min_size(Pos2::new(br.min.x + 1.0, br.max.y - 1.4), Vec2::new(br.width() - 2.0, 1.0)),
                    CornerRadius::ZERO,
                    Color32::from_rgb(245, 245, 245),
                );
            }
            let belt = Rect::from_min_size(min + Vec2::new(w * 0.41, h * 0.04), Vec2::new(w * 0.18, h * 0.90));
            painter.rect_filled(belt, CornerRadius::ZERO, Color32::from_rgb(245, 196, 56));
            painter.rect_stroke(belt, CornerRadius::ZERO, Stroke::new(0.7_f32, Color32::from_rgb(158, 114, 12)), egui::StrokeKind::Inside);
            let buckle = Rect::from_center_size(rect.center(), Vec2::new(w * 0.28, h * 0.20));
            painter.rect_filled(buckle, CornerRadius::same(1), Color32::from_rgb(255, 246, 190));
            painter.rect_stroke(buckle, CornerRadius::same(1), Stroke::new(0.75_f32, Color32::from_rgb(140, 98, 8)), egui::StrokeKind::Outside);
        }
        DownloadCategory::Documents => {
            let doc = Rect::from_min_size(min + Vec2::new(2.0, 1.0), Vec2::new(w - 4.0, h - 2.0));
            paint_folded_doc(painter, doc, Color32::from_rgb(110, 126, 146), 1.0);
            let st = Stroke::new(1.2_f32, Color32::from_rgb(43, 124, 211));
            painter.line_segment([Pos2::new(doc.min.x + 2.5, doc.min.y + doc.height() * 0.46), Pos2::new(doc.max.x - 2.5, doc.min.y + doc.height() * 0.46)], st);
            painter.line_segment([Pos2::new(doc.min.x + 2.5, doc.min.y + doc.height() * 0.63), Pos2::new(doc.max.x - 2.5, doc.min.y + doc.height() * 0.63)], st);
            painter.line_segment([Pos2::new(doc.min.x + 2.5, doc.min.y + doc.height() * 0.80), Pos2::new(doc.max.x - 4.5, doc.min.y + doc.height() * 0.80)], st);
        }
        DownloadCategory::Music => {
            let g = Color32::from_rgb(24, 158, 88);
            painter.circle_filled(min + Vec2::new(w * 0.30, h * 0.76), w * 0.17, g);
            painter.circle_filled(min + Vec2::new(w * 0.72, h * 0.66), w * 0.17, g);
            painter.line_segment([min + Vec2::new(w * 0.44, h * 0.74), min + Vec2::new(w * 0.44, h * 0.22)], Stroke::new(1.7_f32, g));
            painter.line_segment([min + Vec2::new(w * 0.86, h * 0.64), min + Vec2::new(w * 0.86, h * 0.13)], Stroke::new(1.7_f32, g));
            painter.line_segment([min + Vec2::new(w * 0.44, h * 0.24), min + Vec2::new(w * 0.86, h * 0.15)], Stroke::new(2.4_f32, g));
        }
        DownloadCategory::Programs => {
            let win = Rect::from_min_size(min + Vec2::new(1.0, 2.0), Vec2::new(w - 2.0, h - 4.0));
            painter.rect_filled(win, CornerRadius::same(1), Color32::WHITE);
            let bar = Rect::from_min_size(win.min, Vec2::new(win.width(), h * 0.24));
            painter.rect_filled(bar, CornerRadius::same(1), Color32::from_rgb(37, 99, 235));
            painter.circle_filled(Pos2::new(bar.max.x - 2.5, bar.center().y), 1.0, Color32::WHITE);
            painter.rect_stroke(win, CornerRadius::same(1), Stroke::new(1.0_f32, Color32::from_rgb(95, 112, 134)), egui::StrokeKind::Inside);
            // Inner blue play/prompt triangle + command lines
            let tri = vec![
                Pos2::new(win.min.x + 3.0, win.min.y + h * 0.38),
                Pos2::new(win.min.x + 6.2, win.min.y + h * 0.52),
                Pos2::new(win.min.x + 3.0, win.min.y + h * 0.66),
            ];
            painter.add(Shape::convex_polygon(tri, Color32::from_rgb(59, 130, 246), Stroke::NONE));
            let st = Stroke::new(1.15_f32, Color32::from_rgb(100, 116, 139));
            painter.line_segment([Pos2::new(win.min.x + 7.5, win.min.y + h * 0.46), Pos2::new(win.max.x - 2.5, win.min.y + h * 0.46)], st);
            painter.line_segment([Pos2::new(win.min.x + 7.5, win.min.y + h * 0.62), Pos2::new(win.max.x - 4.0, win.min.y + h * 0.62)], st);
        }
        DownloadCategory::Video => {
            // Filmstrip frame + 4 left/right white sprocket holes + blue screen + white play arrow
            let r = Rect::from_min_size(min + Vec2::new(1.0, 2.0), Vec2::new(w - 2.0, h - 4.0));
            painter.rect_filled(r, CornerRadius::same(1), Color32::from_rgb(38, 46, 58));
            for i in 0..4 {
                let sy = r.min.y + 1.4 + (i as f32) * ((r.height() - 2.2) / 3.8);
                painter.rect_filled(Rect::from_min_size(Pos2::new(r.min.x + 1.0, sy), Vec2::new(1.5, 1.3)), CornerRadius::ZERO, Color32::from_rgb(228, 236, 245));
                painter.rect_filled(Rect::from_min_size(Pos2::new(r.max.x - 2.5, sy), Vec2::new(1.5, 1.3)), CornerRadius::ZERO, Color32::from_rgb(228, 236, 245));
            }
            let screen = Rect::from_min_size(r.min + Vec2::new(3.5, 1.5), Vec2::new(r.width() - 7.0, r.height() - 3.0));
            painter.rect_filled(screen, CornerRadius::ZERO, Color32::from_rgb(40, 142, 229));
            let c = screen.center();
            let tri = vec![
                Pos2::new(c.x - 1.6, c.y - 2.3),
                Pos2::new(c.x + 2.3, c.y),
                Pos2::new(c.x - 1.6, c.y + 2.3),
            ];
            painter.add(Shape::convex_polygon(tri, Color32::WHITE, Stroke::NONE));
        }
        DownloadCategory::General => {
            let doc = Rect::from_min_size(min + Vec2::new(2.0, 1.0), Vec2::new(w - 4.0, h - 2.0));
            paint_folded_doc(painter, doc, Color32::from_rgb(120, 132, 148), 1.0);
        }
    }
}

pub fn paint_tree_folder_icon(painter: &egui::Painter, rect: Rect, kind: TreeFolderIcon) {
    let min = rect.min;
    let w = rect.width();
    let h = rect.height();

    if matches!(kind, TreeFolderIcon::QueueChild) {
        let c = rect.center();
        let tri = vec![
            Pos2::new(c.x - 3.2, c.y - 4.2),
            Pos2::new(c.x + 4.2, c.y),
            Pos2::new(c.x - 3.2, c.y + 4.2),
        ];
        painter.add(Shape::convex_polygon(tri, Color32::from_rgb(37, 99, 235), Stroke::NONE));
        return;
    }

    let (top, bot, border) = if matches!(kind, TreeFolderIcon::QueuesRoot) {
        (
            Color32::from_rgb(0xE2, 0xE8, 0xF0),
            Color32::from_rgb(0xB8, 0xC4, 0xD4),
            Color32::from_rgb(0x47, 0x55, 0x69),
        )
    } else {
        (
            Color32::from_rgb(0xFF, 0xE8, 0x85),
            Color32::from_rgb(0xE0, 0xA2, 0x18),
            Color32::from_rgb(0xA6, 0x74, 0x0A),
        )
    };

    // Classic IDM folder polygon: M1,3.5 L6,3.5 L8,5.5 L15,5.5 L15,13.8 L1,13.8 Z
    let sx = w / 16.0;
    let sy = h / 16.0;
    let pt = |x: f32, y: f32| Pos2::new(min.x + x * sx, min.y + y * sy);
    let poly = vec![pt(1.0, 3.5), pt(6.2, 3.5), pt(8.0, 5.4), pt(15.0, 5.4), pt(15.0, 13.8), pt(1.0, 13.8)];

    let mut mesh = Mesh::default();
    let c0 = mesh.vertices.len() as u32;
    mesh.colored_vertex(pt(8.0, 9.0), lerp_color(top, bot, 0.5));
    for p in &poly {
        let t = ((p.y - min.y) / h).clamp(0.0, 1.0);
        mesh.colored_vertex(*p, lerp_color(top, bot, t));
    }
    let n = poly.len() as u32;
    for i in 0..n {
        mesh.add_triangle(c0, c0 + 1 + i, c0 + 1 + ((i + 1) % n));
    }
    painter.add(Shape::mesh(mesh));
    painter.add(Shape::closed_line(poly, Stroke::new(0.85_f32, border)));

    match kind {
        TreeFolderIcon::AllDownloads => {
            let st = Stroke::new(1.7_f32, Color32::from_rgb(0x0E, 0x8C, 0x2C));
            painter.line_segment([pt(11.2, 7.6), pt(11.2, 13.0)], st);
            painter.line_segment([pt(9.2, 10.8), pt(11.2, 13.2)], st);
            painter.line_segment([pt(13.2, 10.8), pt(11.2, 13.2)], st);
        }
        TreeFolderIcon::Unfinished => {
            painter.circle(
                pt(11.8, 11.6),
                3.1 * sx,
                Color32::from_rgb(0xF5, 0x9E, 0x0B),
                Stroke::new(0.75_f32, Color32::from_rgb(0x92, 0x40, 0x0E)),
            );
        }
        TreeFolderIcon::Finished => {
            let st = Stroke::new(1.9_f32, Color32::from_rgb(0x0E, 0x8C, 0x2C));
            painter.line_segment([pt(7.2, 10.6), pt(9.8, 13.2)], st);
            painter.line_segment([pt(9.8, 13.2), pt(14.6, 8.0)], st);
        }
        TreeFolderIcon::QueuesRoot => {
            let clk = pt(11.4, 11.4);
            painter.circle(clk, 3.6 * sx, Color32::WHITE, Stroke::new(0.9_f32, Color32::from_rgb(0x25, 0x63, 0xEB)));
            let st = Stroke::new(1.05_f32, Color32::from_rgb(0x25, 0x63, 0xEB));
            painter.line_segment([clk, pt(11.4, 9.0)], st);
            painter.line_segment([clk, pt(13.1, 12.4)], st);
        }
        TreeFolderIcon::QueueChild => {}
    }
}

pub fn build_app_icon_rgba(size: u32) -> Vec<u8> {
    let mut rgba = vec![0u8; (size * size * 4) as usize];
    let s = size as f32;
    let cx = s * 0.5;
    let cy = s * 0.5;
    let half = s * 0.44;
    let corner = s * 0.18;

    for y in 0..size {
        for x in 0..size {
            let px = x as f32 + 0.5 - cx;
            let py = y as f32 + 0.5 - cy;
            // Signed distance to rounded square
            let qx = px.abs() - (half - corner);
            let qy = py.abs() - (half - corner);
            let dist = (qx.max(0.0).hypot(qy.max(0.0))) + qx.max(qy).min(0.0) - corner;
            let idx = ((y * size + x) * 4) as usize;
            if dist <= 0.5 {
                let edge_aa = (0.5 - dist).clamp(0.0, 1.0);
                let in_shaft = px.abs() <= s * 0.10 && py >= -s * 0.24 && py <= s * 0.06;
                let in_head = py > s * 0.02 && py <= s * 0.24 && px.abs() <= (s * 0.24 - py) * 1.18;
                let in_tray = py >= s * 0.25 && py <= s * 0.31 && px.abs() <= s * 0.24;
                if in_shaft || in_head || in_tray {
                    rgba[idx] = 255;
                    rgba[idx + 1] = 255;
                    rgba[idx + 2] = 255;
                    rgba[idx + 3] = (255.0 * edge_aa) as u8;
                } else {
                    let t = (y as f32 / s).clamp(0.0, 1.0);
                    let sheen = if t < 0.44 { (1.0 - t * 1.5) * 42.0 } else { 0.0 };
                    rgba[idx] = ((20.0 + (1.0 - t) * 32.0 + sheen).min(255.0)) as u8;
                    rgba[idx + 1] = ((112.0 + (1.0 - t) * 56.0 + sheen).min(255.0)) as u8;
                    rgba[idx + 2] = ((212.0 + (1.0 - t) * 38.0 + sheen * 0.5).min(255.0)) as u8;
                    rgba[idx + 3] = (255.0 * edge_aa) as u8;
                }
            }
        }
    }
    rgba
}
