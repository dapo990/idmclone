use crate::models::CompletionPowerAction;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Lang {
    Vi,
    En,
}

impl Lang {
    pub fn from_code(code: &str) -> Self {
        if code.trim().eq_ignore_ascii_case("en") {
            Self::En
        } else {
            Self::Vi
        }
    }

    pub fn code(self) -> &'static str {
        match self {
            Self::Vi => "vi",
            Self::En => "en",
        }
    }
}

pub fn t(lang: Lang, vi: &'static str, en: &'static str) -> &'static str {
    match lang {
        Lang::Vi => vi,
        Lang::En => en,
    }
}

pub fn power_label(lang: Lang, action: CompletionPowerAction) -> &'static str {
    match action {
        CompletionPowerAction::None => t(lang, "Không làm gì", "Do nothing"),
        CompletionPowerAction::ExitApp => t(lang, "Thoát IDM Clone", "Exit IDM Clone"),
        CompletionPowerAction::Sleep => t(lang, "Ngủ (Sleep)", "Sleep"),
        CompletionPowerAction::Hibernate => t(lang, "Ngủ đông (Hibernate)", "Hibernate"),
        CompletionPowerAction::Shutdown => t(lang, "Tắt máy (Shut down)", "Shut down"),
        CompletionPowerAction::Restart => t(lang, "Khởi động lại (Restart)", "Restart"),
        CompletionPowerAction::Lock => t(lang, "Khóa máy (Lock)", "Lock PC"),
    }
}
