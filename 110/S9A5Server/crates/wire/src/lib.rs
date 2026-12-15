//! Framing, typed requests, single-packet encoding and response policy.
pub mod builders;
pub mod frame;
pub mod parsers;
pub mod protocol;
pub mod response;
pub mod templates;

pub use frame::{RequestReader, checked, crc, directory, read_request, send};
pub use protocol::*;
pub use response::rejected;
pub use templates::{Channel, CharacterTemplate, Templates};
