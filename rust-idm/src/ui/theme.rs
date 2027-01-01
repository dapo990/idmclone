use eframe::egui;
use std::path::Path;

#[derive(Clone, Copy)]
#[allow(dead_code)]
pub struct IdmColors {
    pub window_bg: egui::Color32,
    pub panel_bg: egui::Color32,
    pub surface_alt: egui::Color32,
    pub border: egui::Color32,
    pub grid_line: egui::Color32,
    pub text_primary: egui::Color32,
    pub text_muted: egui::Color32,
    pub accent: egui::Color32,
    pub row_hover: egui::Color32,
    pub row_selected: egui::Color32,
    pub row_selected_border: egui::Color32,
    pub chunk_track: egui::Color32,
    pub chunk_active: egui::Color32,
    pub chunk_complete: egui::Color32,
    pub seg_track: egui::Color32,
    pub seg_border: egui::Color32,
    pub button_bg: egui::Color32,
    pub button_border: egui::Color32,
    pub button_hover_bg: egui::Color32,
    pub button_pressed_bg: egui::Color32,
    pub toolbar_bg: egui::Color32,
    pub toolbar_hover_bg: egui::Color32,
    pub toolbar_hover_border: egui::Color32,
    pub warning: egui::Color32,
    pub green: egui::Color32,
    pub folder_gold: egui::Color32,
}

pub fn palette(dark: bool) -> IdmColors {
    if dark {
        IdmColors {
            window_bg: egui::Color32::from_rgb(0x20, 0x20, 0x20),
            panel_bg: egui::Color32::from_rgb(0x19, 0x19, 0x19),
            surface_alt: egui::Color32::from_rgb(0x25, 0x25, 0x28),
            border: egui::Color32::from_rgb(0x3F, 0x3F, 0x46),
            grid_line: egui::Color32::from_rgb(0x2A, 0x2A, 0x2E),
            text_primary: egui::Color32::from_rgb(0xF7, 0xF9, 0xFC),
            text_muted: egui::Color32::from_rgb(0xD2, 0xD9, 0xE4),
            accent: egui::Color32::from_rgb(0x4D, 0xA3, 0xFF),
            row_hover: egui::Color32::from_rgb(0x2A, 0x2D, 0x30),
            row_selected: egui::Color32::from_rgb(0x26, 0x4F, 0x78),
            row_selected_border: egui::Color32::from_rgb(0x3A, 0x72, 0xA8),
            chunk_track: egui::Color32::from_rgb(0x2D, 0x2D, 0x30),
            chunk_active: egui::Color32::from_rgb(0x4D, 0xA3, 0xFF),
            chunk_complete: egui::Color32::from_rgb(0x32, 0xC2, 0x73),
            seg_track: egui::Color32::from_rgb(0x16, 0x16, 0x16),
            seg_border: egui::Color32::from_rgb(0x52, 0x52, 0x52),
            button_bg: egui::Color32::from_rgb(0x33, 0x33, 0x33),
            button_border: egui::Color32::from_rgb(0x55, 0x55, 0x55),
            button_hover_bg: egui::Color32::from_rgb(0x3E, 0x3E, 0x42),
            button_pressed_bg: egui::Color32::from_rgb(0x26, 0x4F, 0x78),
            toolbar_bg: egui::Color32::from_rgb(0x25, 0x25, 0x26),
            toolbar_hover_bg: egui::Color32::from_rgb(0x33, 0x37, 0x3E),
            toolbar_hover_border: egui::Color32::from_rgb(0x4D, 0xA3, 0xFF),
            warning: egui::Color32::from_rgb(0xFB, 0xBF, 0x24),
            green: egui::Color32::from_rgb(0x32, 0xC2, 0x73),
            folder_gold: egui::Color32::from_rgb(0xF0, 0xB9, 0x38),
        }
    } else {
        IdmColors {
            window_bg: egui::Color32::from_rgb(0xF0, 0xF0, 0xF0),
            panel_bg: egui::Color32::from_rgb(0xFF, 0xFF, 0xFF),
            surface_alt: egui::Color32::from_rgb(0xF5, 0xF7, 0xFA),
            border: egui::Color32::from_rgb(0xBC, 0xBC, 0xBC),
            grid_line: egui::Color32::from_rgb(0xE8, 0xEA, 0xEE),
            text_primary: egui::Color32::from_rgb(0x06, 0x09, 0x0E),
            text_muted: egui::Color32::from_rgb(0x22, 0x29, 0x33),
            accent: egui::Color32::from_rgb(0x00, 0x6C, 0xC8),
            row_hover: egui::Color32::from_rgb(0xE5, 0xF3, 0xFF),
            row_selected: egui::Color32::from_rgb(0xCC, 0xE8, 0xFF),
            row_selected_border: egui::Color32::from_rgb(0x99, 0xD1, 0xFF),
            chunk_track: egui::Color32::from_rgb(0xE6, 0xE6, 0xE6),
            chunk_active: egui::Color32::from_rgb(0x1F, 0x7A, 0xE0),
            chunk_complete: egui::Color32::from_rgb(0x06, 0xB0, 0x25),
            seg_track: egui::Color32::from_rgb(0xFF, 0xFF, 0xFF),
            seg_border: egui::Color32::from_rgb(0xA0, 0xA0, 0xA0),
            button_bg: egui::Color32::from_rgb(0xE1, 0xE1, 0xE1),
            button_border: egui::Color32::from_rgb(0xAD, 0xAD, 0xAD),
            button_hover_bg: egui::Color32::from_rgb(0xE5, 0xF1, 0xFB),
            button_pressed_bg: egui::Color32::from_rgb(0xCC, 0xE4, 0xF7),
            toolbar_bg: egui::Color32::from_rgb(0xF5, 0xF6, 0xF7),
            toolbar_hover_bg: egui::Color32::from_rgb(0xDC, 0xEB, 0xFB),
            toolbar_hover_border: egui::Color32::from_rgb(0x7E, 0xB4, 0xEA),
            warning: egui::Color32::from_rgb(0xD9, 0x77, 0x06),
            green: egui::Color32::from_rgb(0x10, 0x7C, 0x10),
            folder_gold: egui::Color32::from_rgb(0xF2, 0xC0, 0x37),
        }
    }
}

pub fn apply_theme(ctx: &egui::Context, dark: bool) {
    let target_theme = if dark { egui::Theme::Dark } else { egui::Theme::Light };
    ctx.set_theme(target_theme);

    let p = palette(dark);
    let mut visuals = if dark {
        egui::Visuals::dark()
    } else {
        egui::Visuals::light()
    };

    visuals.dark_mode = dark;
    visuals.window_fill = p.window_bg;
    visuals.panel_fill = p.panel_bg;
    visuals.extreme_bg_color = p.panel_bg;
    visuals.faint_bg_color = p.surface_alt;
    visuals.override_text_color = Some(p.text_primary);
    visuals.window_stroke = egui::Stroke::new(1.0_f32, p.border);
    visuals.window_corner_radius = egui::CornerRadius::same(2);
    visuals.menu_corner_radius = egui::CornerRadius::same(2);
    visuals.selection.bg_fill = p.row_selected;
    visuals.selection.stroke = egui::Stroke::new(1.0_f32, p.accent);

    visuals.widgets.noninteractive.bg_fill = p.window_bg;
    visuals.widgets.noninteractive.bg_stroke = egui::Stroke::new(1.0_f32, p.border);
    visuals.widgets.noninteractive.fg_stroke = egui::Stroke::new(1.0_f32, p.text_primary);
    visuals.widgets.noninteractive.corner_radius = egui::CornerRadius::same(1);

    visuals.widgets.inactive.bg_fill = p.button_bg;
    visuals.widgets.inactive.weak_bg_fill = p.button_bg;
    visuals.widgets.inactive.bg_stroke = egui::Stroke::new(1.0_f32, p.button_border);
    visuals.widgets.inactive.fg_stroke = egui::Stroke::new(1.0_f32, p.text_primary);
    visuals.widgets.inactive.corner_radius = egui::CornerRadius::same(2);

    visuals.widgets.hovered.bg_fill = p.button_hover_bg;
    visuals.widgets.hovered.weak_bg_fill = p.button_hover_bg;
    visuals.widgets.hovered.bg_stroke = egui::Stroke::new(1.0_f32, p.toolbar_hover_border);
    visuals.widgets.hovered.fg_stroke = egui::Stroke::new(1.0_f32, p.text_primary);
    visuals.widgets.hovered.corner_radius = egui::CornerRadius::same(2);

    visuals.widgets.active.bg_fill = p.button_pressed_bg;
    visuals.widgets.active.bg_stroke = egui::Stroke::new(1.0_f32, p.accent);
    visuals.widgets.active.fg_stroke = egui::Stroke::new(1.0_f32, p.text_primary);
    visuals.widgets.active.corner_radius = egui::CornerRadius::same(2);

    visuals.widgets.open.bg_fill = p.button_pressed_bg;
    visuals.widgets.open.weak_bg_fill = p.button_pressed_bg;
    visuals.widgets.open.bg_stroke = egui::Stroke::new(1.0_f32, p.accent);
    visuals.widgets.open.fg_stroke = egui::Stroke::new(1.0_f32, p.text_primary);
    visuals.widgets.open.corner_radius = egui::CornerRadius::same(2);

    ctx.set_visuals_of(target_theme, visuals.clone());
    ctx.set_visuals(visuals);

    ctx.tessellation_options_mut(|o| {
        o.round_text_to_pixels = true;
    });

    ctx.all_styles_mut(|s| {
        s.text_styles.insert(egui::TextStyle::Small, egui::FontId::proportional(12.5_f32));
        s.text_styles.insert(egui::TextStyle::Body, egui::FontId::proportional(13.8_f32));
        s.text_styles.insert(egui::TextStyle::Button, egui::FontId::proportional(13.5_f32));
        s.text_styles.insert(egui::TextStyle::Monospace, egui::FontId::monospace(13.0_f32));
        s.text_styles.insert(egui::TextStyle::Heading, egui::FontId::proportional(17.0_f32));
        s.spacing.item_spacing = egui::vec2(6.0_f32, 4.0_f32);
        s.spacing.button_padding = egui::vec2(9.0_f32, 4.0_f32);
        s.spacing.interact_size.y = 24.0_f32;
        s.spacing.icon_width = 16.0_f32;
    });
}

pub fn load_windows_fonts(ctx: &egui::Context) {
    let mut fonts = egui::FontDefinitions::default();
    // Paired with native Win32 GDI TrueType bytecode hinting ("Segoe UI Semilight" -12px 9pt) in vendor/epaint
    let candidates: &[&str] = &[
        r"C:\Windows\Fonts\segoeuisl.ttf",
        r"C:\Windows\Fonts\segoeui.ttf",
        r"C:\Windows\Fonts\tahoma.ttf",
        r"C:\Windows\Fonts\arial.ttf",
    ];
    for path in candidates {
        if Path::new(path).exists() {
            if let Ok(bytes) = std::fs::read(path) {
                fonts
                    .font_data
                    .insert("win_ui".to_owned(), std::sync::Arc::new(egui::FontData::from_owned(bytes)));
                fonts
                    .families
                    .entry(egui::FontFamily::Proportional)
                    .or_default()
                    .insert(0, "win_ui".to_owned());
                break;
            }
        }
    }
    let mono_path = r"C:\Windows\Fonts\consola.ttf";
    if Path::new(mono_path).exists() {
        if let Ok(bytes) = std::fs::read(mono_path) {
            fonts
                .font_data
                .insert("win_mono".to_owned(), std::sync::Arc::new(egui::FontData::from_owned(bytes)));
            fonts
                .families
                .entry(egui::FontFamily::Monospace)
                .or_default()
                .insert(0, "win_mono".to_owned());
        }
    }
    ctx.set_fonts(fonts);
}
