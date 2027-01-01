use std::collections::BTreeMap;
use std::sync::Arc;

use emath::{vec2, GuiRounding, Vec2};

use crate::{
    mutex::{Mutex, RwLock},
    text::FontTweak,
    TextureAtlas,
};

#[cfg(target_os = "windows")]
mod win_gdi {
    use core::ffi::c_void;

    #[repr(C)]
    #[derive(Clone, Copy, Default)]
    pub struct POINT {
        pub x: i32,
        pub y: i32,
    }

    #[repr(C)]
    #[derive(Clone, Copy, Default)]
    pub struct GLYPHMETRICS {
        pub gm_black_box_x: u32,
        pub gm_black_box_y: u32,
        pub gm_pt_glyph_origin: POINT,
        pub gm_cell_inc_x: i16,
        pub gm_cell_inc_y: i16,
    }

    #[repr(C)]
    #[derive(Clone, Copy)]
    pub struct FIXED {
        pub fract: u16,
        pub value: i16,
    }

    #[repr(C)]
    #[derive(Clone, Copy)]
    pub struct MAT2 {
        pub e_m11: FIXED,
        pub e_m12: FIXED,
        pub e_m21: FIXED,
        pub e_m22: FIXED,
    }

    #[repr(C)]
    #[derive(Clone, Copy, Default)]
    pub struct TEXTMETRICW {
        pub tm_height: i32,
        pub tm_ascent: i32,
        pub tm_descent: i32,
        pub tm_internal_leading: i32,
        pub tm_external_leading: i32,
        pub tm_ave_char_width: i32,
        pub tm_max_char_width: i32,
        pub tm_weight: i32,
        pub tm_overhang: i32,
        pub tm_digitized_aspect_x: i32,
        pub tm_digitized_aspect_y: i32,
        pub tm_first_char: u16,
        pub tm_last_char: u16,
        pub tm_default_char: u16,
        pub tm_break_char: u16,
        pub tm_italic: u8,
        pub tm_underlined: u8,
        pub tm_struck_out: u8,
        pub tm_pitch_and_family: u8,
        pub tm_char_set: u8,
    }

    pub const GGO_METRICS: u32 = 0;
    pub const GGO_GRAY8_BITMAP: u32 = 6;
    pub const GDI_ERROR: u32 = 0xFFFF_FFFF;

    #[link(name = "gdi32")]
    extern "system" {
        pub fn CreateCompatibleDC(hdc: *mut c_void) -> *mut c_void;
        pub fn DeleteDC(hdc: *mut c_void) -> i32;
        pub fn SelectObject(hdc: *mut c_void, h: *mut c_void) -> *mut c_void;
        pub fn DeleteObject(ho: *mut c_void) -> i32;
        pub fn CreateFontW(
            c_height: i32,
            c_width: i32,
            c_escapement: i32,
            c_orientation: i32,
            c_weight: i32,
            b_italic: u32,
            b_underline: u32,
            b_strike_out: u32,
            i_char_set: u32,
            i_out_precision: u32,
            i_clip_precision: u32,
            i_quality: u32,
            i_pitch_and_family: u32,
            psz_face_name: *const u16,
        ) -> *mut c_void;
        pub fn GetTextMetricsW(hdc: *mut c_void, lptm: *mut TEXTMETRICW) -> i32;
        pub fn GetGlyphOutlineW(
            hdc: *mut c_void,
            u_char: u32,
            fu_format: u32,
            lpgm: *mut GLYPHMETRICS,
            cj_buffer: u32,
            pv_buffer: *mut u8,
            lpmat2: *const MAT2,
        ) -> u32;
    }

    pub const IDENTITY_MAT2: MAT2 = MAT2 {
        e_m11: FIXED { fract: 0, value: 1 },
        e_m12: FIXED { fract: 0, value: 0 },
        e_m21: FIXED { fract: 0, value: 0 },
        e_m22: FIXED { fract: 0, value: 1 },
    };

    pub struct GdiFontHandle(pub *mut c_void);
    unsafe impl Send for GdiFontHandle {}
    unsafe impl Sync for GdiFontHandle {}

    impl Drop for GdiFontHandle {
        fn drop(&mut self) {
            if !self.0.is_null() {
                unsafe {
                    let _ = DeleteObject(self.0);
                }
            }
        }
    }
}

// ----------------------------------------------------------------------------

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(serde::Deserialize, serde::Serialize))]
pub struct UvRect {
    /// X/Y offset for nice rendering (unit: points).
    pub offset: Vec2,

    /// Screen size (in points) of this glyph.
    /// Note that the height is different from the font height.
    pub size: Vec2,

    /// Top left corner UV in texture.
    pub min: [u16; 2],

    /// Bottom right corner (exclusive).
    pub max: [u16; 2],
}

impl UvRect {
    pub fn is_nothing(&self) -> bool {
        self.min == self.max
    }
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct GlyphInfo {
    /// Used for pair-kerning.
    ///
    /// Doesn't need to be unique.
    /// Use `ab_glyph::GlyphId(0)` if you just want to have an id, and don't care.
    pub(crate) id: ab_glyph::GlyphId,

    /// Unit: points.
    pub advance_width: f32,

    /// Texture coordinates.
    pub uv_rect: UvRect,
}

impl Default for GlyphInfo {
    /// Basically a zero-width space.
    fn default() -> Self {
        Self {
            id: ab_glyph::GlyphId(0),
            advance_width: 0.0,
            uv_rect: Default::default(),
        }
    }
}

// ----------------------------------------------------------------------------

/// A specific font with a size.
/// The interface uses points as the unit for everything.
pub struct FontImpl {
    name: String,
    ab_glyph_font: ab_glyph::FontArc,

    /// Maximum character height
    scale_in_pixels: u32,

    height_in_points: f32,

    // move each character by this much (hack)
    y_offset_in_points: f32,

    ascent: f32,
    pixels_per_point: f32,
    glyph_info_cache: RwLock<ahash::HashMap<char, GlyphInfo>>, // TODO(emilk): standard Mutex
    atlas: Arc<Mutex<TextureAtlas>>,
    #[cfg(target_os = "windows")]
    gdi_font: Option<win_gdi::GdiFontHandle>,
}

impl FontImpl {
    pub fn new(
        atlas: Arc<Mutex<TextureAtlas>>,
        pixels_per_point: f32,
        name: String,
        ab_glyph_font: ab_glyph::FontArc,
        scale_in_pixels: f32,
        tweak: FontTweak,
    ) -> Self {
        assert!(scale_in_pixels > 0.0);
        assert!(pixels_per_point > 0.0);

        use ab_glyph::{Font, ScaleFont};
        let scaled = ab_glyph_font.as_scaled(scale_in_pixels);
        let mut ascent = (scaled.ascent() / pixels_per_point).round_ui();
        let mut descent = (scaled.descent() / pixels_per_point).round_ui();
        let mut line_gap = (scaled.line_gap() / pixels_per_point).round_ui();

        // Tweak the scale as the user desired
        let scale_in_pixels = scale_in_pixels * tweak.scale;
        let scale_in_points = scale_in_pixels / pixels_per_point;

        let baseline_offset = (scale_in_points * tweak.baseline_offset_factor).round_ui();

        let y_offset_points =
            ((scale_in_points * tweak.y_offset_factor) + tweak.y_offset).round_ui();

        // Center scaled glyphs properly:
        let height = ascent + descent;
        let y_offset_points = y_offset_points - (1.0 - tweak.scale) * 0.5 * height;

        // Round to an even number of physical pixels to get even kerning.
        // See https://github.com/emilk/egui/issues/382
        let scale_in_pixels = scale_in_pixels.round() as u32;

        // Round to closest pixel:
        let y_offset_in_points = (y_offset_points * pixels_per_point).round() / pixels_per_point;

        #[cfg(target_os = "windows")]
        let gdi_font = {
            let candidates: &[(&str, i32)] = if name == "win_ui" {
                &[("Segoe UI Semilight\0", 350), ("Segoe UI\0", 400)]
            } else if name == "win_mono" {
                &[("Consolas\0", 400)]
            } else {
                &[]
            };
            if candidates.is_empty() {
                None
            } else {
                unsafe {
                    // Undo fonts.rs font_scaling (= height_unscaled / units_per_em, ~1.3301 for Segoe UI)
                    // so 13.2..13.8px maps to authentic Win32 -12px (9pt) instead of -16px (12pt)!
                    let units_per_em = ab_glyph_font.units_per_em().unwrap_or(2048.0);
                    let font_scaling = (ab_glyph_font.height_unscaled() / units_per_em).max(1.0);
                    let true_em_px = (scale_in_pixels as f32) / font_scaling;
                    let em_px = (true_em_px * 0.90).round().max(9.0) as i32;

                    let mut chosen_hf = core::ptr::null_mut();
                    for &(face_str, weight) in candidates {
                        let wide: Vec<u16> = face_str.encode_utf16().collect();
                        let hf = win_gdi::CreateFontW(
                            -em_px,
                            0,
                            0,
                            0,
                            weight,
                            0,
                            0,
                            0,
                            1, // DEFAULT_CHARSET
                            0,
                            0,
                            4, // ANTIALIASED_QUALITY (TrueType bytecode grid-fitted 65-level grayscale)
                            0,
                            wide.as_ptr(),
                        );
                        if !hf.is_null() {
                            chosen_hf = hf;
                            break;
                        }
                    }

                    if chosen_hf.is_null() {
                        None
                    } else {
                        let hdc = win_gdi::CreateCompatibleDC(core::ptr::null_mut());
                        if !hdc.is_null() {
                            let old = win_gdi::SelectObject(hdc, chosen_hf);
                            let mut tm = win_gdi::TEXTMETRICW::default();
                            if win_gdi::GetTextMetricsW(hdc, &mut tm) != 0 && tm.tm_ascent > 0 {
                                ascent = (tm.tm_ascent as f32 / pixels_per_point).round_ui();
                                descent = -(tm.tm_descent as f32 / pixels_per_point).round_ui();
                                line_gap = 0.0;
                            }
                            let _ = win_gdi::SelectObject(hdc, old);
                            let _ = win_gdi::DeleteDC(hdc);
                        }
                        Some(win_gdi::GdiFontHandle(chosen_hf))
                    }
                }
            }
        };

        Self {
            name,
            ab_glyph_font,
            scale_in_pixels,
            height_in_points: ascent - descent + line_gap,
            y_offset_in_points,
            ascent: ascent + baseline_offset,
            pixels_per_point,
            glyph_info_cache: Default::default(),
            atlas,
            #[cfg(target_os = "windows")]
            gdi_font,
        }
    }

    /// Code points that will always be replaced by the replacement character.
    ///
    /// See also [`invisible_char`].
    fn ignore_character(&self, chr: char) -> bool {
        use crate::text::FontDefinitions;

        if !FontDefinitions::builtin_font_names().contains(&self.name.as_str()) {
            return false;
        }

        if self.name == "emoji-icon-font" {
            // HACK: https://github.com/emilk/egui/issues/1284 https://github.com/jslegers/emoji-icon-font/issues/18
            // Don't show the wrong fullwidth capital letters:
            if 'Ｓ' <= chr && chr <= 'Ｙ' {
                return true;
            }
        }

        matches!(
            chr,
            // Strip out a religious symbol with secondary nefarious interpretation:
            '\u{534d}' | '\u{5350}' |

            // Ignore ubuntu-specific stuff in `Ubuntu-Light.ttf`:
            '\u{E0FF}' | '\u{EFFD}' | '\u{F0FF}' | '\u{F200}'
        )
    }

    /// An un-ordered iterator over all supported characters.
    fn characters(&self) -> impl Iterator<Item = char> + '_ {
        use ab_glyph::Font as _;
        self.ab_glyph_font
            .codepoint_ids()
            .map(|(_, chr)| chr)
            .filter(|&chr| !self.ignore_character(chr))
    }

    /// `\n` will result in `None`
    fn glyph_info(&self, c: char) -> Option<GlyphInfo> {
        {
            if let Some(glyph_info) = self.glyph_info_cache.read().get(&c) {
                return Some(*glyph_info);
            }
        }

        if self.ignore_character(c) {
            return None; // these will result in the replacement character when rendering
        }

        if c == '\t' {
            if let Some(space) = self.glyph_info(' ') {
                let glyph_info = GlyphInfo {
                    advance_width: crate::text::TAB_SIZE as f32 * space.advance_width,
                    ..space
                };
                self.glyph_info_cache.write().insert(c, glyph_info);
                return Some(glyph_info);
            }
        }

        if c == '\u{2009}' {
            // Thin space, often used as thousands deliminator: 1 234 567 890
            // https://www.compart.com/en/unicode/U+2009
            // https://en.wikipedia.org/wiki/Thin_space

            if let Some(space) = self.glyph_info(' ') {
                let em = self.height_in_points; // TODO(emilk): is this right?
                let advance_width = f32::min(em / 6.0, space.advance_width * 0.5);
                let glyph_info = GlyphInfo {
                    advance_width,
                    ..space
                };
                self.glyph_info_cache.write().insert(c, glyph_info);
                return Some(glyph_info);
            }
        }

        if invisible_char(c) {
            let glyph_info = GlyphInfo::default();
            self.glyph_info_cache.write().insert(c, glyph_info);
            return Some(glyph_info);
        }

        // Add new character:
        use ab_glyph::Font as _;
        let glyph_id = self.ab_glyph_font.glyph_id(c);

        if glyph_id.0 == 0 {
            None // unsupported character
        } else {
            #[cfg(target_os = "windows")]
            if let Some(glyph_info) = self.try_allocate_glyph_gdi(c, glyph_id) {
                self.glyph_info_cache.write().insert(c, glyph_info);
                return Some(glyph_info);
            }
            let glyph_info = self.allocate_glyph(glyph_id);
            self.glyph_info_cache.write().insert(c, glyph_info);
            Some(glyph_info)
        }
    }

    #[inline]
    pub fn pair_kerning(
        &self,
        last_glyph_id: ab_glyph::GlyphId,
        glyph_id: ab_glyph::GlyphId,
    ) -> f32 {
        #[cfg(target_os = "windows")]
        if self.gdi_font.is_some() {
            return 0.0;
        }
        use ab_glyph::{Font as _, ScaleFont};
        self.ab_glyph_font
            .as_scaled(self.scale_in_pixels as f32)
            .kern(last_glyph_id, glyph_id)
            / self.pixels_per_point
    }

    /// Height of one row of text in points.
    ///
    /// Returns a value rounded to [`emath::GUI_ROUNDING`].
    #[inline(always)]
    pub fn row_height(&self) -> f32 {
        self.height_in_points
    }

    #[inline(always)]
    pub fn pixels_per_point(&self) -> f32 {
        self.pixels_per_point
    }

    /// This is the distance from the top to the baseline.
    ///
    /// Unit: points.
    #[inline(always)]
    pub fn ascent(&self) -> f32 {
        self.ascent
    }

    fn allocate_glyph(&self, glyph_id: ab_glyph::GlyphId) -> GlyphInfo {
        assert!(glyph_id.0 != 0);
        use ab_glyph::{Font as _, ScaleFont};

        let glyph = glyph_id.with_scale_and_position(
            self.scale_in_pixels as f32,
            ab_glyph::Point { x: 0.0, y: 0.0 },
        );

        let uv_rect = self.ab_glyph_font.outline_glyph(glyph).map(|glyph| {
            let bb = glyph.px_bounds();
            let glyph_width = bb.width() as usize;
            let glyph_height = bb.height() as usize;
            if glyph_width == 0 || glyph_height == 0 {
                UvRect::default()
            } else {
                let glyph_pos = {
                    let atlas = &mut self.atlas.lock();
                    let (glyph_pos, image) = atlas.allocate((glyph_width, glyph_height));
                    glyph.draw(|x, y, v| {
                        if 0.0 < v {
                            let px = glyph_pos.0 + x as usize;
                            let py = glyph_pos.1 + y as usize;
                            image[(px, py)] = v;
                        }
                    });
                    glyph_pos
                };

                let offset_in_pixels = vec2(bb.min.x, bb.min.y);
                let offset =
                    offset_in_pixels / self.pixels_per_point + self.y_offset_in_points * Vec2::Y;
                UvRect {
                    offset,
                    size: vec2(glyph_width as f32, glyph_height as f32) / self.pixels_per_point,
                    min: [glyph_pos.0 as u16, glyph_pos.1 as u16],
                    max: [
                        (glyph_pos.0 + glyph_width) as u16,
                        (glyph_pos.1 + glyph_height) as u16,
                    ],
                }
            }
        });
        let uv_rect = uv_rect.unwrap_or_default();

        let advance_width_in_points = self
            .ab_glyph_font
            .as_scaled(self.scale_in_pixels as f32)
            .h_advance(glyph_id)
            / self.pixels_per_point;

        GlyphInfo {
            id: glyph_id,
            advance_width: advance_width_in_points,
            uv_rect,
        }
    }

    #[cfg(target_os = "windows")]
    fn try_allocate_glyph_gdi(&self, c: char, glyph_id: ab_glyph::GlyphId) -> Option<GlyphInfo> {
        let hfont = self.gdi_font.as_ref()?.0;
        let code = c as u32;
        if code > 0xFFFF {
            return None;
        }
        unsafe {
            let hdc = win_gdi::CreateCompatibleDC(core::ptr::null_mut());
            if hdc.is_null() {
                return None;
            }
            let old = win_gdi::SelectObject(hdc, hfont);
            let mut gm = win_gdi::GLYPHMETRICS::default();
            let req = win_gdi::GetGlyphOutlineW(
                hdc,
                code,
                win_gdi::GGO_GRAY8_BITMAP,
                &mut gm,
                0,
                core::ptr::null_mut(),
                &win_gdi::IDENTITY_MAT2,
            );

            let res = if req == win_gdi::GDI_ERROR {
                // Whitespace chars (e.g. ' ') may return 0 or GDI_ERROR on bitmap query; query metrics
                let mres = win_gdi::GetGlyphOutlineW(
                    hdc,
                    code,
                    win_gdi::GGO_METRICS,
                    &mut gm,
                    0,
                    core::ptr::null_mut(),
                    &win_gdi::IDENTITY_MAT2,
                );
                if mres == win_gdi::GDI_ERROR {
                    None
                } else {
                    Some(GlyphInfo {
                        id: glyph_id,
                        advance_width: (gm.gm_cell_inc_x as f32) / self.pixels_per_point,
                        uv_rect: UvRect::default(),
                    })
                }
            } else if req == 0 || gm.gm_black_box_x == 0 || gm.gm_black_box_y == 0 {
                Some(GlyphInfo {
                    id: glyph_id,
                    advance_width: (gm.gm_cell_inc_x as f32) / self.pixels_per_point,
                    uv_rect: UvRect::default(),
                })
            } else {
                let mut buf = vec![0u8; req as usize];
                let written = win_gdi::GetGlyphOutlineW(
                    hdc,
                    code,
                    win_gdi::GGO_GRAY8_BITMAP,
                    &mut gm,
                    req,
                    buf.as_mut_ptr(),
                    &win_gdi::IDENTITY_MAT2,
                );
                if written == win_gdi::GDI_ERROR {
                    None
                } else {
                    let gw = gm.gm_black_box_x as usize;
                    let gh = gm.gm_black_box_y as usize;
                    let stride = (gw + 3) & !3;
                    let glyph_pos = {
                        let atlas = &mut self.atlas.lock();
                        let (glyph_pos, image) = atlas.allocate((gw, gh));
                        for y in 0..gh {
                            let row_off = y * stride;
                            for x in 0..gw {
                                if let Some(&raw) = buf.get(row_off + x) {
                                    if raw > 0 {
                                        let v = (raw.min(64) as f32) / 64.0;
                                        image[(glyph_pos.0 + x, glyph_pos.1 + y)] = v;
                                    }
                                }
                            }
                        }
                        glyph_pos
                    };
                    let offset_in_pixels = vec2(
                        gm.gm_pt_glyph_origin.x as f32,
                        -(gm.gm_pt_glyph_origin.y as f32),
                    );
                    let offset = offset_in_pixels / self.pixels_per_point
                        + self.y_offset_in_points * Vec2::Y;
                    let uv_rect = UvRect {
                        offset,
                        size: vec2(gw as f32, gh as f32) / self.pixels_per_point,
                        min: [glyph_pos.0 as u16, glyph_pos.1 as u16],
                        max: [(glyph_pos.0 + gw) as u16, (glyph_pos.1 + gh) as u16],
                    };
                    Some(GlyphInfo {
                        id: glyph_id,
                        advance_width: (gm.gm_cell_inc_x as f32) / self.pixels_per_point,
                        uv_rect,
                    })
                }
            };

            let _ = win_gdi::SelectObject(hdc, old);
            let _ = win_gdi::DeleteDC(hdc);
            res
        }
    }
}

type FontIndex = usize;

// TODO(emilk): rename?
/// Wrapper over multiple [`FontImpl`] (e.g. a primary + fallbacks for emojis)
pub struct Font {
    fonts: Vec<Arc<FontImpl>>,

    /// Lazily calculated.
    characters: Option<BTreeMap<char, Vec<String>>>,

    replacement_glyph: (FontIndex, GlyphInfo),
    pixels_per_point: f32,
    row_height: f32,
    glyph_info_cache: ahash::HashMap<char, (FontIndex, GlyphInfo)>,
}

impl Font {
    pub fn new(fonts: Vec<Arc<FontImpl>>) -> Self {
        if fonts.is_empty() {
            return Self {
                fonts,
                characters: None,
                replacement_glyph: Default::default(),
                pixels_per_point: 1.0,
                row_height: 0.0,
                glyph_info_cache: Default::default(),
            };
        }

        let pixels_per_point = fonts[0].pixels_per_point();
        let row_height = fonts[0].row_height();

        let mut slf = Self {
            fonts,
            characters: None,
            replacement_glyph: Default::default(),
            pixels_per_point,
            row_height,
            glyph_info_cache: Default::default(),
        };

        const PRIMARY_REPLACEMENT_CHAR: char = '◻'; // white medium square
        const FALLBACK_REPLACEMENT_CHAR: char = '?'; // fallback for the fallback

        let replacement_glyph = slf
            .glyph_info_no_cache_or_fallback(PRIMARY_REPLACEMENT_CHAR)
            .or_else(|| slf.glyph_info_no_cache_or_fallback(FALLBACK_REPLACEMENT_CHAR))
            .unwrap_or_else(|| {
                #[cfg(feature = "log")]
                log::warn!(
                    "Failed to find replacement characters {PRIMARY_REPLACEMENT_CHAR:?} or {FALLBACK_REPLACEMENT_CHAR:?}. Will use empty glyph."
                );
                (0, GlyphInfo::default())
            });
        slf.replacement_glyph = replacement_glyph;

        slf
    }

    pub fn preload_characters(&mut self, s: &str) {
        for c in s.chars() {
            self.glyph_info(c);
        }
    }

    pub fn preload_common_characters(&mut self) {
        // Preload the printable ASCII characters [32, 126] (which excludes control codes):
        const FIRST_ASCII: usize = 32; // 32 == space
        const LAST_ASCII: usize = 126;
        for c in (FIRST_ASCII..=LAST_ASCII).map(|c| c as u8 as char) {
            self.glyph_info(c);
        }
        self.glyph_info('°');
        self.glyph_info(crate::text::PASSWORD_REPLACEMENT_CHAR);
    }

    /// All supported characters, and in which font they are available in.
    pub fn characters(&mut self) -> &BTreeMap<char, Vec<String>> {
        self.characters.get_or_insert_with(|| {
            let mut characters: BTreeMap<char, Vec<String>> = Default::default();
            for font in &self.fonts {
                for chr in font.characters() {
                    characters.entry(chr).or_default().push(font.name.clone());
                }
            }
            characters
        })
    }

    #[inline(always)]
    pub fn round_to_pixel(&self, point: f32) -> f32 {
        (point * self.pixels_per_point).round() / self.pixels_per_point
    }

    /// Height of one row of text. In points.
    ///
    /// Returns a value rounded to [`emath::GUI_ROUNDING`].
    #[inline(always)]
    pub fn row_height(&self) -> f32 {
        self.row_height
    }

    pub fn uv_rect(&self, c: char) -> UvRect {
        self.glyph_info_cache
            .get(&c)
            .map(|gi| gi.1.uv_rect)
            .unwrap_or_default()
    }

    /// Width of this character in points.
    pub fn glyph_width(&mut self, c: char) -> f32 {
        self.glyph_info(c).1.advance_width
    }

    /// Can we display this glyph?
    pub fn has_glyph(&mut self, c: char) -> bool {
        self.glyph_info(c) != self.replacement_glyph // TODO(emilk): this is a false negative if the user asks about the replacement character itself 🤦‍♂️
    }

    /// Can we display all the glyphs in this text?
    pub fn has_glyphs(&mut self, s: &str) -> bool {
        s.chars().all(|c| self.has_glyph(c))
    }

    /// `\n` will (intentionally) show up as the replacement character.
    fn glyph_info(&mut self, c: char) -> (FontIndex, GlyphInfo) {
        if let Some(font_index_glyph_info) = self.glyph_info_cache.get(&c) {
            return *font_index_glyph_info;
        }

        let font_index_glyph_info = self.glyph_info_no_cache_or_fallback(c);
        let font_index_glyph_info = font_index_glyph_info.unwrap_or(self.replacement_glyph);
        self.glyph_info_cache.insert(c, font_index_glyph_info);
        font_index_glyph_info
    }

    #[inline]
    pub(crate) fn font_impl_and_glyph_info(&mut self, c: char) -> (Option<&FontImpl>, GlyphInfo) {
        if self.fonts.is_empty() {
            return (None, self.replacement_glyph.1);
        }
        let (font_index, glyph_info) = self.glyph_info(c);
        let font_impl = &self.fonts[font_index];
        (Some(font_impl), glyph_info)
    }

    pub(crate) fn ascent(&self) -> f32 {
        if let Some(first) = self.fonts.first() {
            first.ascent()
        } else {
            self.row_height
        }
    }

    fn glyph_info_no_cache_or_fallback(&mut self, c: char) -> Option<(FontIndex, GlyphInfo)> {
        for (font_index, font_impl) in self.fonts.iter().enumerate() {
            if let Some(glyph_info) = font_impl.glyph_info(c) {
                self.glyph_info_cache.insert(c, (font_index, glyph_info));
                return Some((font_index, glyph_info));
            }
        }
        None
    }
}

/// Code points that will always be invisible (zero width).
///
/// See also [`FontImpl::ignore_character`].
#[inline]
fn invisible_char(c: char) -> bool {
    if c == '\r' {
        // A character most vile and pernicious. Don't display it.
        return true;
    }

    // See https://github.com/emilk/egui/issues/336

    // From https://www.fileformat.info/info/unicode/category/Cf/list.htm

    // TODO(emilk): heed bidi characters

    matches!(
        c,
        '\u{200B}' // ZERO WIDTH SPACE
            | '\u{200C}' // ZERO WIDTH NON-JOINER
            | '\u{200D}' // ZERO WIDTH JOINER
            | '\u{200E}' // LEFT-TO-RIGHT MARK
            | '\u{200F}' // RIGHT-TO-LEFT MARK
            | '\u{202A}' // LEFT-TO-RIGHT EMBEDDING
            | '\u{202B}' // RIGHT-TO-LEFT EMBEDDING
            | '\u{202C}' // POP DIRECTIONAL FORMATTING
            | '\u{202D}' // LEFT-TO-RIGHT OVERRIDE
            | '\u{202E}' // RIGHT-TO-LEFT OVERRIDE
            | '\u{2060}' // WORD JOINER
            | '\u{2061}' // FUNCTION APPLICATION
            | '\u{2062}' // INVISIBLE TIMES
            | '\u{2063}' // INVISIBLE SEPARATOR
            | '\u{2064}' // INVISIBLE PLUS
            | '\u{2066}' // LEFT-TO-RIGHT ISOLATE
            | '\u{2067}' // RIGHT-TO-LEFT ISOLATE
            | '\u{2068}' // FIRST STRONG ISOLATE
            | '\u{2069}' // POP DIRECTIONAL ISOLATE
            | '\u{206A}' // INHIBIT SYMMETRIC SWAPPING
            | '\u{206B}' // ACTIVATE SYMMETRIC SWAPPING
            | '\u{206C}' // INHIBIT ARABIC FORM SHAPING
            | '\u{206D}' // ACTIVATE ARABIC FORM SHAPING
            | '\u{206E}' // NATIONAL DIGIT SHAPES
            | '\u{206F}' // NOMINAL DIGIT SHAPES
            | '\u{FEFF}' // ZERO WIDTH NO-BREAK SPACE
    )
}
