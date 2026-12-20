//! Minimal, zero-dependency XML parser for MusiCue `workspace.xml` documents.

use crate::error::ModelError;

const MAX_DEPTH: usize = 64;

#[derive(Debug, Clone)]
pub struct XmlElement {
    pub name: String,
    pub attributes: Vec<(String, String)>,
    pub children: Vec<XmlElement>,
}

impl XmlElement {
    pub fn attr(&self, key: &str) -> Option<&str> {
        self.attributes
            .iter()
            .find(|(k, _)| k == key)
            .map(|(_, v)| v.as_str())
    }

    pub fn child(&self, name: &str) -> Option<&XmlElement> {
        self.children.iter().find(|c| c.name == name)
    }
}

pub fn parse_xml(input: &str) -> Result<XmlElement, ModelError> {
    let input = input.strip_prefix('\u{feff}').unwrap_or(input);
    let mut parser = Parser {
        src: input,
        pos: 0,
    };
    parser.skip_misc()?;
    let root = parser.parse_element(0)?;
    Ok(root)
}

struct Parser<'a> {
    src: &'a str,
    pos: usize,
}

impl<'a> Parser<'a> {
    fn rest(&self) -> &'a str {
        &self.src[self.pos..]
    }

    fn peek(&self) -> Option<char> {
        self.rest().chars().next()
    }

    fn advance_bytes(&mut self, n: usize) {
        self.pos += n;
    }

    fn skip_ws(&mut self) {
        let trimmed = self.rest().trim_start();
        self.pos = self.src.len() - trimmed.len();
    }

    fn skip_misc(&mut self) -> Result<(), ModelError> {
        loop {
            self.skip_ws();
            let rest = self.rest();
            if rest.starts_with("<?") {
                let end = rest.find("?>").ok_or_else(|| {
                    ModelError::Musicue("Unterminated XML processing instruction.".into())
                })?;
                self.advance_bytes(end + 2);
            } else if rest.starts_with("<!--") {
                let end = rest
                    .find("-->")
                    .ok_or_else(|| ModelError::Musicue("Unterminated XML comment.".into()))?;
                self.advance_bytes(end + 3);
            } else if rest.starts_with("<!DOCTYPE") {
                let end = rest
                    .find('>')
                    .ok_or_else(|| ModelError::Musicue("Unterminated XML DOCTYPE.".into()))?;
                self.advance_bytes(end + 1);
            } else {
                break;
            }
        }
        Ok(())
    }

    fn parse_element(&mut self, depth: usize) -> Result<XmlElement, ModelError> {
        if depth > MAX_DEPTH {
            return Err(ModelError::Musicue(
                "MusiCue workspace XML exceeds maximum nesting depth.".into(),
            ));
        }
        if !self.rest().starts_with('<') {
            return Err(ModelError::Musicue("Expected '<' in workspace XML.".into()));
        }
        self.advance_bytes(1);
        let name = self.parse_name()?;
        if name.is_empty() {
            return Err(ModelError::Musicue("Empty XML element name.".into()));
        }

        let mut attributes = Vec::new();
        loop {
            self.skip_ws();
            let rest = self.rest();
            if rest.starts_with("/>") {
                self.advance_bytes(2);
                return Ok(XmlElement {
                    name,
                    attributes,
                    children: Vec::new(),
                });
            }
            if rest.starts_with('>') {
                self.advance_bytes(1);
                break;
            }
            if rest.is_empty() {
                return Err(ModelError::Musicue(format!(
                    "Unterminated start tag <{name}> in workspace XML."
                )));
            }
            let key = self.parse_name()?;
            if key.is_empty() {
                return Err(ModelError::Musicue(format!(
                    "Invalid attribute in <{name}>."
                )));
            }
            self.skip_ws();
            if !self.rest().starts_with('=') {
                return Err(ModelError::Musicue(format!(
                    "Expected '=' after attribute '{key}' in <{name}>."
                )));
            }
            self.advance_bytes(1);
            self.skip_ws();
            let value = self.parse_attr_value()?;
            attributes.push((key, value));
        }

        let mut children = Vec::new();
        loop {
            let rest = self.rest();
            let Some(lt) = rest.find('<') else {
                return Err(ModelError::Musicue(format!(
                    "Missing closing tag </{name}> in workspace XML."
                )));
            };
            self.advance_bytes(lt);
            let rest = self.rest();
            if rest.starts_with("</") {
                self.advance_bytes(2);
                let close_name = self.parse_name()?;
                self.skip_ws();
                if !self.rest().starts_with('>') {
                    return Err(ModelError::Musicue(format!(
                        "Unterminated closing tag </{close_name}>."
                    )));
                }
                self.advance_bytes(1);
                if close_name != name {
                    return Err(ModelError::Musicue(format!(
                        "Mismatched closing tag </{close_name}> for <{name}>."
                    )));
                }
                break;
            } else if rest.starts_with("<!--") {
                let end = rest
                    .find("-->")
                    .ok_or_else(|| ModelError::Musicue("Unterminated XML comment.".into()))?;
                self.advance_bytes(end + 3);
            } else if rest.starts_with("<![CDATA[") {
                let end = rest
                    .find("]]>")
                    .ok_or_else(|| ModelError::Musicue("Unterminated CDATA section.".into()))?;
                self.advance_bytes(end + 3);
            } else if rest.starts_with("<?") {
                let end = rest.find("?>").ok_or_else(|| {
                    ModelError::Musicue("Unterminated XML processing instruction.".into())
                })?;
                self.advance_bytes(end + 2);
            } else {
                children.push(self.parse_element(depth + 1)?);
            }
        }

        Ok(XmlElement {
            name,
            attributes,
            children,
        })
    }

    fn parse_name(&mut self) -> Result<String, ModelError> {
        let start = self.pos;
        while let Some(ch) = self.peek() {
            if ch.is_alphanumeric() || matches!(ch, '_' | '-' | ':' | '.') {
                self.advance_bytes(ch.len_utf8());
            } else {
                break;
            }
        }
        Ok(self.src[start..self.pos].to_owned())
    }

    fn parse_attr_value(&mut self) -> Result<String, ModelError> {
        let quote = match self.peek() {
            Some(q @ ('"' | '\'')) => q,
            _ => {
                return Err(ModelError::Musicue(
                    "Attribute value must be quoted in workspace XML.".into(),
                ));
            }
        };
        self.advance_bytes(1);
        let start = self.pos;
        let rel_end = self.rest().find(quote).ok_or_else(|| {
            ModelError::Musicue("Unterminated attribute value in workspace XML.".into())
        })?;
        let raw = &self.src[start..start + rel_end];
        self.advance_bytes(rel_end + 1);
        decode_entities(raw)
    }
}

fn decode_entities(raw: &str) -> Result<String, ModelError> {
    if !raw.contains('&') {
        return Ok(raw.to_owned());
    }
    let mut out = String::with_capacity(raw.len());
    let mut rest = raw;
    while let Some(amp) = rest.find('&') {
        out.push_str(&rest[..amp]);
        let after = &rest[amp + 1..];
        let Some(semi) = after.find(';') else {
            return Err(ModelError::Musicue(
                "Unterminated XML entity reference.".into(),
            ));
        };
        let entity = &after[..semi];
        match entity {
            "amp" => out.push('&'),
            "lt" => out.push('<'),
            "gt" => out.push('>'),
            "quot" => out.push('"'),
            "apos" => out.push('\''),
            _ if entity.starts_with("#x") || entity.starts_with("#X") => {
                let code = u32::from_str_radix(&entity[2..], 16)
                    .ok()
                    .and_then(char::from_u32)
                    .ok_or_else(|| {
                        ModelError::Musicue(format!("Invalid XML hex entity '&{entity};'."))
                    })?;
                out.push(code);
            }
            _ if entity.starts_with('#') => {
                let code = entity[1..]
                    .parse::<u32>()
                    .ok()
                    .and_then(char::from_u32)
                    .ok_or_else(|| {
                        ModelError::Musicue(format!("Invalid XML numeric entity '&{entity};'."))
                    })?;
                out.push(code);
            }
            _ => {
                return Err(ModelError::Musicue(format!(
                    "Unknown XML entity '&{entity};'."
                )));
            }
        }
        rest = &after[semi + 1..];
    }
    out.push_str(rest);
    Ok(out)
}
