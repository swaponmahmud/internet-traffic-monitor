//! Cell reading direction follows OOXML context rules, independently of sheet geometry.

use egui::epaint::text::{ByteIndex, LayoutJob, TextDirection};
use gridcraft_engine::model::ReadingOrder;
use unicode_segmentation::UnicodeSegmentation as _;

pub(crate) fn cell_direction(order: Option<ReadingOrder>, text: &str) -> TextDirection {
    match order.unwrap_or_default() {
        ReadingOrder::LeftToRight => TextDirection::LeftToRight,
        ReadingOrder::RightToLeft => TextDirection::RightToLeft,
        ReadingOrder::Context => match text.chars().find(|ch| !ch.is_whitespace()).map(unicode_bidi::bidi_class) {
            Some(unicode_bidi::BidiClass::R | unicode_bidi::BidiClass::AL) => TextDirection::RightToLeft,
            _ => TextDirection::LeftToRight,
        },
    }
}

fn is_bengali(ch: char) -> bool {
    matches!(ch, '\u{0980}'..='\u{09ff}')
}

/// Give Bengali text its own shaping run when the selected font also draws Latin or another script.
/// epaint guesses one script per run, so an English prefix would otherwise stop Bengali conjuncts
/// from forming. Keep common characters with the preceding script, and only cut between graphemes.
pub(crate) fn split_bengali_sections(job: &mut LayoutJob) {
    if job.text.is_ascii() || !job.text.chars().any(is_bengali) {
        return;
    }

    let mut last_bengali = None;
    let mut boundaries = job
        .text
        .grapheme_indices(true)
        .filter_map(|(index, grapheme)| {
            let bengali = if grapheme.chars().any(is_bengali) {
                true
            } else if grapheme.chars().any(|ch| matches!(unicode_bidi::bidi_class(ch), unicode_bidi::BidiClass::L | unicode_bidi::BidiClass::R | unicode_bidi::BidiClass::AL)) {
                false
            } else {
                return None;
            };
            last_bengali.replace(bengali).filter(|&last| last != bengali).map(|_| ByteIndex(index))
        })
        .peekable();

    if boundaries.peek().is_none() {
        return;
    }

    for mut section in std::mem::take(&mut job.sections) {
        while let Some(&boundary) = boundaries.peek() {
            if boundary >= section.byte_range.end {
                break;
            }
            boundaries.next();
            if boundary > section.byte_range.start {
                let mut first = section.clone();
                first.byte_range.end = boundary;
                job.sections.push(first);
                section.byte_range.start = boundary;
                section.leading_space = 0.0;
            }
        }
        job.sections.push(section);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn context_uses_the_first_non_whitespace_character() {
        for text in ["مرحبا 123", "  עברית", "\n\tالعربية"] {
            assert_eq!(cell_direction(None, text), TextDirection::RightToLeft);
        }
        for text in ["123 مرحبا", "(مرحبا)", "ABC العربية", "", "   "] {
            assert_eq!(cell_direction(None, text), TextDirection::LeftToRight);
        }
        assert_eq!(cell_direction(Some(ReadingOrder::LeftToRight), "مرحبا"), TextDirection::LeftToRight);
        assert_eq!(cell_direction(Some(ReadingOrder::RightToLeft), "123 ABC"), TextDirection::RightToLeft);
    }

    #[test]
    fn bengali_sections_preserve_formatting_and_join_controls() {
        let mut job = LayoutJob::default();
        let mut italic = egui::TextFormat::simple(egui::FontId::proportional(14.0), egui::Color32::RED);
        italic.italics = true;
        let formula_reference = egui::TextFormat::simple(egui::FontId::proportional(14.0), egui::Color32::BLUE);
        job.append("A\u{301} ক্\u{200d}ষ ক্\u{200c}ষ ১২৩ ", 5.0, italic.clone());
        job.append("B2", 2.0, formula_reference.clone());
        job.append(" বাংলা English", 0.0, italic.clone());
        split_bengali_sections(&mut job);

        let sections: Vec<_> = job.sections.iter().map(|section| {
            (job.text.get(section.byte_range.start.0..section.byte_range.end.0), section.leading_space, &section.format)
        }).collect();
        assert_eq!(sections, [
            (Some("A\u{301} "), 5.0, &italic),
            (Some("ক্\u{200d}ষ ক্\u{200c}ষ ১২৩ "), 0.0, &italic),
            (Some("B2"), 2.0, &formula_reference),
            (Some(" "), 0.0, &italic),
            (Some("বাংলা "), 0.0, &italic),
            (Some("English"), 0.0, &italic),
        ]);
    }

    #[cfg(target_os = "windows")]
    #[test]
    fn bengali_conjunct_shapes_after_latin_in_a_named_font() {
        let windows = std::env::var_os("WINDIR").unwrap_or_else(|| "C:\\Windows".into());
        let fonts_dir = std::path::PathBuf::from(windows).join("Fonts");
        let Some(bytes) = ["Nirmala.ttf", "Nirmala.ttc"].into_iter().find_map(|name| std::fs::read(fonts_dir.join(name)).ok()) else {
            eprintln!("skipped: Windows Nirmala UI font unavailable");
            return;
        };
        let family = egui::FontFamily::Name("Nirmala UI for mixed Bengali test".into());
        let mut fonts = egui::FontDefinitions::default();
        fonts.font_data.insert("nirmala".into(), std::sync::Arc::new(egui::FontData::from_owned(bytes)));
        fonts.families.insert(family.clone(), vec!["nirmala".into()]);
        let ctx = egui::Context::default();
        ctx.set_fonts(fonts);
        let _ = ctx.run_ui(egui::RawInput::default(), |_| {});
        let bengali_ink = |text: &str| {
            let mut job = LayoutJob::simple(text.into(), egui::FontId::new(16.0, family.clone()), egui::Color32::BLACK, f32::INFINITY);
            split_bengali_sections(&mut job);
            let galley = ctx.fonts_mut(|fonts| fonts.layout_job(job));
            galley.rows.iter().flat_map(|row| row.glyphs.iter()).filter(|glyph| is_bengali(glyph.chr) && glyph.uv_rect.size.x > 0.0).count()
        };
        let conjunct = bengali_ink("ক্ষ");
        assert!(conjunct > 0 && conjunct < bengali_ink("ক্\u{200c}ষ"));
        assert_eq!(bengali_ink("ABC ক্ষ"), conjunct);
        assert_eq!(bengali_ink("ক্ষ ABC"), conjunct);
    }
}
