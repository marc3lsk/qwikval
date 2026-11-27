//! Query matching: the query is split on whitespace; a text matches when it contains
//! every term (case-insensitive substring, any order). `"quoted text"` is one term.

use std::ops::Range;

#[derive(Clone, Debug, Default, PartialEq)]
pub struct Query {
    /// Lower-cased, non-empty.
    pub terms: Vec<String>,
}

impl Query {
    pub fn parse(s: &str) -> Self {
        let mut terms = vec![];
        let mut cur = String::new();
        let mut quoted = false;
        for c in s.chars() {
            match c {
                '"' => {
                    quoted = !quoted;
                    if !cur.is_empty() {
                        terms.push(std::mem::take(&mut cur));
                    }
                }
                c if c.is_whitespace() && !quoted => {
                    if !cur.is_empty() {
                        terms.push(std::mem::take(&mut cur));
                    }
                }
                c => cur.extend(c.to_lowercase()),
            }
        }
        if !cur.is_empty() {
            terms.push(cur);
        }
        Query { terms }
    }

    pub fn is_empty(&self) -> bool {
        self.terms.is_empty()
    }

    /// `lower` must already be lower-cased.
    pub fn matches_lower(&self, lower: &str) -> bool {
        self.terms.iter().all(|t| lower.contains(t.as_str()))
    }

    /// Byte ranges in `text` to highlight (sorted, merged). Empty when lower-casing
    /// changes byte offsets (rare Unicode cases) – then nothing is highlighted.
    pub fn highlights(&self, text: &str) -> Vec<Range<usize>> {
        if self.terms.is_empty() {
            return vec![];
        }
        let lower = text.to_lowercase();
        if lower.len() != text.len() {
            return vec![];
        }
        let mut rs: Vec<Range<usize>> = vec![];
        for t in &self.terms {
            let mut from = 0;
            while let Some(p) = lower[from..].find(t.as_str()) {
                let s = from + p;
                rs.push(s..s + t.len());
                from = s + t.len().max(1);
                if from >= lower.len() {
                    break;
                }
            }
        }
        rs.sort_by_key(|r| r.start);
        let mut out: Vec<Range<usize>> = vec![];
        for r in rs {
            match out.last_mut() {
                Some(l) if r.start <= l.end => l.end = l.end.max(r.end),
                _ => out.push(r),
            }
        }
        // only char boundaries are safe to slice at
        out.retain(|r| text.is_char_boundary(r.start) && text.is_char_boundary(r.end));
        out
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parse_terms_and_quotes() {
        assert_eq!(Query::parse("  Foo bar ").terms, vec!["foo", "bar"]);
        assert_eq!(
            Query::parse(r#"api "dev key" x"#).terms,
            vec!["api", "dev key", "x"]
        );
        assert!(Query::parse("   ").is_empty());
    }

    #[test]
    fn all_terms_any_order() {
        let q = Query::parse("key prod");
        assert!(q.matches_lower("prod_api_key=123"));
        assert!(!q.matches_lower("dev_api_key=123"));
    }

    #[test]
    fn highlights_merge() {
        let q = Query::parse("ab bc");
        assert_eq!(q.highlights("xABCx"), vec![1..4]);
        assert_eq!(Query::parse("a").highlights("aXa"), vec![0..1, 2..3]);
    }
}
