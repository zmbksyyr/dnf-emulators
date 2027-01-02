use crate::{u16at, u32at};
use anyhow::{Result, ensure};

pub struct Request {
    pub slot: u16,
    pub choice: Option<(u8, u8, u32)>,
}

impl Request {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(
            matches!(body.len(), 8 | 14) && u32at(body, 2)? == 1,
            "Unsupported gift box request shape"
        );
        let choice = if body.len() == 8 {
            ensure!(body[6..] == [0, 0], "Unsupported fixed gift mode");
            None
        } else {
            ensure!(body[12..] == [0, 0], "Unsupported gift attributes");
            let template = u32at(body, 8)?;
            ensure!(template != 0, "Missing gift selection");
            Some((body[6], body[7], template))
        };
        Ok(Self {
            slot: u16at(body, 0)?,
            choice,
        })
    }
}

#[test]
fn gift_boxes_request_supports_only_current_single_open_shapes() {
    let fixed = [70, 0, 1, 0, 0, 0, 0, 0];
    assert_eq!(Request::parse(&fixed).unwrap().slot, 70);
    let selected = [70, 0, 1, 0, 0, 0, 2, 0, 99, 0, 0, 0, 0, 0];
    assert_eq!(Request::parse(&selected).unwrap().choice, Some((2, 0, 99)));
    for body in [&fixed[..6], &selected[..13], &[70, 0, 2, 0, 0, 0, 0, 0]] {
        assert!(Request::parse(body).is_err());
    }
    let mut invalid = selected;
    invalid[12] = 1;
    assert!(Request::parse(&invalid).is_err());
}
