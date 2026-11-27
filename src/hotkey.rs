//! Parsing of hotkey strings like "Win+Alt+V" / "Ctrl+Shift+F12" into `global_hotkey::HotKey`.
//!
//! Avoid Ctrl+Alt combos on Slovak/German layouts: Ctrl+Alt = AltGr, which types characters (AltGr+V = @).

use global_hotkey::hotkey::{Code, HotKey, Modifiers};

pub fn parse(s: &str) -> Result<HotKey, String> {
    let mut mods = Modifiers::empty();
    let mut code: Option<Code> = None;
    for part in s.split('+').map(str::trim).filter(|p| !p.is_empty()) {
        match part.to_ascii_lowercase().as_str() {
            "ctrl" | "control" => mods |= Modifiers::CONTROL,
            "alt" => mods |= Modifiers::ALT,
            "shift" => mods |= Modifiers::SHIFT,
            "win" | "super" | "meta" => mods |= Modifiers::META, // mapped to MOD_WIN
            k => {
                if code.is_some() {
                    return Err(format!("\"{s}\": more than one key"));
                }
                code = Some(key_code(k).ok_or_else(|| format!("\"{s}\": unknown key \"{part}\""))?);
            }
        }
    }
    let code = code.ok_or_else(|| format!("\"{s}\": no key"))?;
    if mods.is_empty() {
        return Err(format!(
            "\"{s}\": needs at least one modifier (Ctrl, Alt, Shift, Win)"
        ));
    }
    Ok(HotKey::new(Some(mods), code))
}

fn key_code(k: &str) -> Option<Code> {
    use Code::*;
    const LETTERS: [Code; 26] = [
        KeyA, KeyB, KeyC, KeyD, KeyE, KeyF, KeyG, KeyH, KeyI, KeyJ, KeyK, KeyL, KeyM, KeyN, KeyO,
        KeyP, KeyQ, KeyR, KeyS, KeyT, KeyU, KeyV, KeyW, KeyX, KeyY, KeyZ,
    ];
    const DIGITS: [Code; 10] = [
        Digit0, Digit1, Digit2, Digit3, Digit4, Digit5, Digit6, Digit7, Digit8, Digit9,
    ];
    const FKEYS: [Code; 24] = [
        F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12, F13, F14, F15, F16, F17, F18, F19, F20,
        F21, F22, F23, F24,
    ];
    let b = k.as_bytes();
    if b.len() == 1 {
        let c = b[0];
        if c.is_ascii_lowercase() {
            return Some(LETTERS[(c - b'a') as usize]);
        }
        if c.is_ascii_digit() {
            return Some(DIGITS[(c - b'0') as usize]);
        }
    }
    if let Some(n) = k.strip_prefix('f').and_then(|n| n.parse::<usize>().ok()) {
        return FKEYS.get(n.checked_sub(1)?).copied();
    }
    Some(match k {
        "space" => Space,
        "insert" | "ins" => Insert,
        "delete" | "del" => Delete,
        "home" => Home,
        "end" => End,
        "pageup" | "pgup" => PageUp,
        "pagedown" | "pgdn" => PageDown,
        "enter" | "return" => Enter,
        "tab" => Tab,
        "`" | "backquote" => Backquote,
        "," | "comma" => Comma,
        "." | "period" => Period,
        "/" | "slash" => Slash,
        ";" | "semicolon" => Semicolon,
        "-" | "minus" => Minus,
        "=" | "equal" => Equal,
        "pause" => Pause,
        "scrolllock" => ScrollLock,
        _ => return None,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_common_forms() {
        assert_eq!(
            parse("Win+Alt+V").unwrap(),
            HotKey::new(Some(Modifiers::META | Modifiers::ALT), Code::KeyV)
        );
        assert_eq!(
            parse("ctrl + shift + f12").unwrap(),
            HotKey::new(Some(Modifiers::CONTROL | Modifiers::SHIFT), Code::F12)
        );
        assert_eq!(
            parse("Alt+Space").unwrap(),
            HotKey::new(Some(Modifiers::ALT), Code::Space)
        );
    }

    #[test]
    fn rejects_bad_input() {
        assert!(parse("V").is_err());
        assert!(parse("Ctrl+").is_err());
        assert!(parse("Ctrl+A+B").is_err());
        assert!(parse("Ctrl+Foo").is_err());
    }
}
