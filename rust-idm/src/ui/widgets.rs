use crate::models::{DownloadSegment, SegmentStatus};
use crate::ui::theme::IdmColors;
use eframe::egui::{self, Color32, CornerRadius, Pos2, Rect, Stroke};

pub fn draw_idm_progress_bar(
    ui: &mut egui::Ui,
    size: egui::Vec2,
    value_pct: f64,
    label: Option<&str>,
    is_active: bool,
    is_indeterminate: bool,
    is_paused: bool,
    is_error: bool,
    phase: f32,
    pal: &IdmColors,
) {
    let (rect, _) = ui.allocate_exact_size(size, egui::Sense::hover());
    if !ui.is_rect_visible(rect) {
        return;
    }

    let p = ui.painter();
    p.rect_filled(rect, CornerRadius::ZERO, pal.chunk_track);

    let (top_c, mid_l, mid_d, bot_c) = if is_error {
        (
            Color32::from_rgb(255, 205, 205),
            Color32::from_rgb(244, 130, 130),
            Color32::from_rgb(206, 36, 36),
            Color32::from_rgb(226, 62, 62),
        )
    } else if is_paused {
        (
            Color32::from_rgb(255, 236, 179),
            Color32::from_rgb(248, 200, 90),
            Color32::from_rgb(217, 132, 12),
            Color32::from_rgb(234, 156, 36),
        )
    } else {
        // Authentic Windows Vista/7/10 2-band Aero green gloss using theme colors
        (
            Color32::from_rgb(205, 255, 205),
            Color32::from_rgb(152, 234, 152),
            pal.chunk_complete,
            Color32::from_rgb(40, 212, 70),
        )
    };

    let inner = rect.shrink(1.0);
    let mut active_fill: Option<Rect> = None;

    if is_indeterminate && !is_paused && !is_error {
        let pulse_w = (inner.width() * 0.28).max(40.0);
        let x = inner.min.x + phase * (inner.width() + pulse_w) - pulse_w;
        let pulse_rect = Rect::from_min_size(Pos2::new(x, inner.min.y), egui::Vec2::new(pulse_w, inner.height())).intersect(inner);
        if pulse_rect.width() > 0.5 {
            paint_aero_band(p, pulse_rect, top_c, mid_l, mid_d, bot_c);
            active_fill = Some(pulse_rect);
        }
    } else {
        let pct = (value_pct / 100.0).clamp(0.0, 1.0) as f32;
        let fill_w = inner.width() * pct;
        if fill_w > 0.5 {
            let fill_rect = Rect::from_min_size(inner.min, egui::Vec2::new(fill_w, inner.height()));
            paint_aero_band(p, fill_rect, top_c, mid_l, mid_d, bot_c);
            active_fill = Some(fill_rect);

            if is_active && !is_paused && !is_error && fill_w > 8.0 {
                let sheen_w = (fill_w * 0.42).clamp(32.0, 92.0);
                let sheen_x = inner.min.x + phase * (fill_w + sheen_w) - sheen_w;
                let sheen_rect = Rect::from_min_size(Pos2::new(sheen_x, inner.min.y), egui::Vec2::new(sheen_w, inner.height())).intersect(fill_rect);
                if sheen_rect.width() > 1.0 {
                    paint_horizontal_sheen(p, sheen_rect, Color32::WHITE, 62);
                }
            }
        }
    }

    p.rect_stroke(rect, CornerRadius::ZERO, Stroke::new(1.0_f32, pal.border), egui::StrokeKind::Inside);

    if let Some(txt) = label {
        if !txt.is_empty() {
            let text_color = if active_fill.is_some_and(|r| r.contains(rect.center())) && !is_error {
                Color32::BLACK
            } else {
                pal.text_primary
            };
            p.text(
                rect.center(),
                egui::Align2::CENTER_CENTER,
                txt,
                egui::FontId::proportional(13.0_f32),
                text_color,
            );
        }
    }
}

pub fn draw_segment_progress_bar(
    ui: &mut egui::Ui,
    size: egui::Vec2,
    total_bytes: Option<u64>,
    segments: &[DownloadSegment],
    is_completed: bool,
    is_animating: bool,
    is_merging: bool,
    phase: f32,
    pal: &IdmColors,
) {
    let (rect, _) = ui.allocate_exact_size(size, egui::Sense::hover());
    if !ui.is_rect_visible(rect) {
        return;
    }

    let p = ui.painter();
    p.rect_filled(rect, CornerRadius::ZERO, pal.seg_track);
    let inner = rect.shrink(1.0);

    if is_completed {
        paint_aero_band(
            p,
            inner,
            Color32::from_rgb(160, 245, 175),
            Color32::from_rgb(80, 215, 100),
            pal.chunk_complete,
            Color32::from_rgb(35, 200, 60),
        );
    } else if let Some(total) = total_bytes.filter(|&t| t > 0) {
        if !segments.is_empty() {
            let total_f = total as f32;
            let pulse = 0.5 + 0.5 * (phase * std::f32::consts::TAU).sin();
            let mut ticks = Vec::with_capacity(segments.len());

            for seg in segments {
                if seg.end_byte < seg.start_byte {
                    continue;
                }
                let x_start = inner.min.x + ((seg.start_byte as f32 / total_f) * inner.width()).clamp(0.0, inner.width());
                let seg_w = (((seg.end_byte - seg.start_byte + 1) as f32) / total_f) * inner.width();
                let seg_total = seg.total_bytes().max(1) as f32;
                let done_w = (seg_w * (seg.downloaded_bytes.min(seg.total_bytes()) as f32 / seg_total)).min(inner.max.x - x_start);
                ticks.push(x_start);

                if done_w > 0.4 {
                    let seg_rect = Rect::from_min_size(Pos2::new(x_start, inner.min.y), egui::Vec2::new(done_w, inner.height()));
                    paint_aero_band(
                        p,
                        seg_rect,
                        Color32::from_rgb(112, 188, 255),
                        Color32::from_rgb(56, 146, 242),
                        Color32::from_rgb(24, 108, 210),
                        Color32::from_rgb(18, 90, 185),
                    );

                    if is_animating && seg.status == SegmentStatus::Receiving && done_w > 3.0 {
                        let sheen_w = (done_w * 0.44).clamp(10.0, 32.0);
                        let sheen_x = x_start + phase * (done_w + sheen_w) - sheen_w;
                        let sheen_r = Rect::from_min_size(Pos2::new(sheen_x, inner.min.y), egui::Vec2::new(sheen_w, inner.height())).intersect(seg_rect);
                        if sheen_r.width() > 1.0 {
                            paint_horizontal_sheen(p, sheen_r, Color32::WHITE, 72);
                        }

                        let tip_alpha = (150.0 + 100.0 * pulse) as u8;
                        let tip_x = (x_start + done_w - 2.5).max(x_start);
                        p.rect_filled(
                            Rect::from_min_size(Pos2::new(tip_x, inner.min.y), egui::Vec2::new((x_start + done_w - tip_x).min(2.5), inner.height())),
                            CornerRadius::ZERO,
                            Color32::from_rgba_unmultiplied(195, 245, 255, tip_alpha),
                        );
                    }
                } else if is_animating && seg.status == SegmentStatus::Connecting {
                    let alpha = (110.0 + 135.0 * pulse) as u8;
                    p.rect_filled(
                        Rect::from_min_size(Pos2::new(x_start, inner.min.y), egui::Vec2::new(seg_w.clamp(2.0, 3.5), inner.height())),
                        CornerRadius::ZERO,
                        Color32::from_rgba_unmultiplied(60, 155, 255, alpha),
                    );
                }
            }

            // Signature IDM PINK/MAGENTA 1.5px start-position vertical boundary lines
            let pink_pen = Stroke::new(1.5_f32, Color32::from_rgb(245, 36, 152));
            for tx in ticks {
                let x = tx.round().clamp(inner.min.x + 1.0, inner.max.x - 1.0);
                p.line_segment([Pos2::new(x, inner.min.y), Pos2::new(x, inner.max.y)], pink_pen);
            }

            if is_merging {
                let wave_w = (inner.width() * 0.28).max(44.0);
                let wave_x = inner.min.x + phase * (inner.width() + wave_w) - wave_w;
                let wave_r = Rect::from_min_size(Pos2::new(wave_x, inner.min.y), egui::Vec2::new(wave_w, inner.height())).intersect(inner);
                if wave_r.width() > 1.0 {
                    paint_horizontal_sheen(p, wave_r, Color32::from_rgb(80, 235, 130), 145);
                }
            }
        }
    }

    p.rect_stroke(rect, CornerRadius::ZERO, Stroke::new(1.0_f32, pal.seg_border), egui::StrokeKind::Inside);
}

fn paint_aero_band(p: &egui::Painter, rect: Rect, top: Color32, mid_l: Color32, mid_d: Color32, bot: Color32) {
    let mid_y = rect.min.y + rect.height() * 0.45;
    let upper = Rect::from_min_max(rect.min, Pos2::new(rect.max.x, mid_y));
    let lower = Rect::from_min_max(Pos2::new(rect.min.x, mid_y), rect.max);

    let mut mesh = egui::Mesh::default();
    let idx0 = mesh.vertices.len() as u32;
    mesh.colored_vertex(upper.left_top(), top);
    mesh.colored_vertex(upper.right_top(), top);
    mesh.colored_vertex(upper.right_bottom(), mid_l);
    mesh.colored_vertex(upper.left_bottom(), mid_l);
    mesh.add_triangle(idx0, idx0 + 1, idx0 + 2);
    mesh.add_triangle(idx0, idx0 + 2, idx0 + 3);

    let idx1 = mesh.vertices.len() as u32;
    mesh.colored_vertex(lower.left_top(), mid_d);
    mesh.colored_vertex(lower.right_top(), mid_d);
    mesh.colored_vertex(lower.right_bottom(), bot);
    mesh.colored_vertex(lower.left_bottom(), bot);
    mesh.add_triangle(idx1, idx1 + 1, idx1 + 2);
    mesh.add_triangle(idx1, idx1 + 2, idx1 + 3);

    p.add(egui::Shape::mesh(mesh));
}

pub fn paint_vertical_gradient(p: &egui::Painter, rect: Rect, stops: &[(f32, Color32)]) {
    if stops.len() < 2 || rect.width() <= 0.0 || rect.height() <= 0.0 {
        return;
    }
    let mut mesh = egui::Mesh::default();
    for pair in stops.windows(2) {
        let (t0, c0) = pair[0];
        let (t1, c1) = pair[1];
        let y0 = rect.min.y + rect.height() * t0.clamp(0.0, 1.0);
        let y1 = rect.min.y + rect.height() * t1.clamp(0.0, 1.0);
        if y1 <= y0 {
            continue;
        }
        let idx = mesh.vertices.len() as u32;
        mesh.colored_vertex(Pos2::new(rect.min.x, y0), c0);
        mesh.colored_vertex(Pos2::new(rect.max.x, y0), c0);
        mesh.colored_vertex(Pos2::new(rect.max.x, y1), c1);
        mesh.colored_vertex(Pos2::new(rect.min.x, y1), c1);
        mesh.add_triangle(idx, idx + 1, idx + 2);
        mesh.add_triangle(idx, idx + 2, idx + 3);
    }
    p.add(egui::Shape::mesh(mesh));
}

fn paint_horizontal_sheen(p: &egui::Painter, rect: Rect, base: Color32, peak_alpha: u8) {
    if rect.width() <= 1.0 || rect.height() <= 0.5 {
        return;
    }
    let [r, g, b, _] = base.to_srgba_unmultiplied();
    let c_edge = Color32::from_rgba_unmultiplied(r, g, b, 0);
    let c_mid = Color32::from_rgba_unmultiplied(r, g, b, peak_alpha);
    let mx = rect.center().x;

    let mut mesh = egui::Mesh::default();
    mesh.colored_vertex(Pos2::new(rect.min.x, rect.min.y), c_edge);
    mesh.colored_vertex(Pos2::new(mx, rect.min.y), c_mid);
    mesh.colored_vertex(Pos2::new(mx, rect.max.y), c_mid);
    mesh.colored_vertex(Pos2::new(rect.min.x, rect.max.y), c_edge);
    mesh.add_triangle(0, 1, 2);
    mesh.add_triangle(0, 2, 3);

    mesh.colored_vertex(Pos2::new(mx, rect.min.y), c_mid);
    mesh.colored_vertex(Pos2::new(rect.max.x, rect.min.y), c_edge);
    mesh.colored_vertex(Pos2::new(rect.max.x, rect.max.y), c_edge);
    mesh.colored_vertex(Pos2::new(mx, rect.max.y), c_mid);
    mesh.add_triangle(4, 5, 6);
    mesh.add_triangle(4, 6, 7);

    p.add(egui::Shape::mesh(mesh));
}
