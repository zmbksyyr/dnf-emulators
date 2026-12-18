pub mod directory;

use crate::{Packet, u16at, u32at};
use anyhow::{Result, ensure};
use std::io::{ErrorKind, Read, Write};

pub fn crc(b: &[u8]) -> u32 {
    let mut s = u32::MAX;
    for &v in b {
        s ^= u32::from(v);
        for _ in 0..8 {
            s = (s >> 1) ^ if s & 1 != 0 { 0x4db89129 } else { 0 }
        }
    }
    !s
}
pub const REQUEST_HEADER: usize = 13;
type Request = (u16, u16, Vec<u8>);

fn request_size(header: &[u8]) -> Result<usize> {
    let size = u32at(header, 3)? as usize;
    ensure!(
        header[0] <= 1 && (REQUEST_HEADER..=1 << 20).contains(&size),
        "invalid game frame"
    );
    Ok(size)
}

fn decode_request(frame: &mut Vec<u8>) -> Result<Request> {
    ensure!(crc(&frame[11..]) == u32at(frame, 7)?, "invalid CRC");
    Ok((
        u16at(frame, 1)?,
        u16at(frame, 11)?,
        frame.split_off(REQUEST_HEADER),
    ))
}

pub fn read_request(r: &mut impl Read) -> Result<Request> {
    let mut frame = vec![0; REQUEST_HEADER];
    r.read_exact(&mut frame)?;
    frame.resize(request_size(&frame)?, 0);
    r.read_exact(&mut frame[REQUEST_HEADER..])?;
    decode_request(&mut frame)
}

pub struct RequestReader {
    frame: Vec<u8>,
    used: usize,
}

impl Default for RequestReader {
    fn default() -> Self {
        Self {
            frame: vec![0; REQUEST_HEADER],
            used: 0,
        }
    }
}

impl RequestReader {
    /// Valid immediately after advance returns a complete, verified request.
    pub fn packet_type(&self) -> u8 {
        self.frame[0]
    }

    /// Retains a partially received frame across socket read timeouts.
    pub fn advance(&mut self, r: &mut impl Read) -> Result<Option<Request>> {
        match r.read(&mut self.frame[self.used..]) {
            Ok(0) => return Err(std::io::Error::from(ErrorKind::UnexpectedEof).into()),
            Ok(read) => self.used += read,
            Err(error)
                if matches!(
                    error.kind(),
                    ErrorKind::Interrupted | ErrorKind::TimedOut | ErrorKind::WouldBlock
                ) =>
            {
                return Ok(None);
            }
            Err(error) => return Err(error.into()),
        }
        if self.used == REQUEST_HEADER && self.frame.len() == REQUEST_HEADER {
            self.frame.resize(request_size(&self.frame)?, 0);
        }
        if self.used != self.frame.len() {
            return Ok(None);
        }
        self.used = 0;
        decode_request(&mut self.frame).map(Some)
    }
}

#[cfg(test)]
mod request_reader_tests {
    use super::*;
    use std::io;

    #[test]
    fn keeps_partial_header_and_body_through_timeout() {
        let mut frame = [0; REQUEST_HEADER + 2];
        frame[0] = 1;
        frame[1..3].copy_from_slice(&41_u16.to_le_bytes());
        frame[3..7].copy_from_slice(&15_u32.to_le_bytes());
        frame[11..].copy_from_slice(&[8, 0, 4, 0]);
        let checksum = crc(&frame[11..]);
        frame[7..11].copy_from_slice(&checksum.to_le_bytes());

        let mut reader = RequestReader::default();
        let mut timeout = Timeout;
        assert!(reader.advance(&mut &frame[..5]).unwrap().is_none());
        assert!(reader.advance(&mut timeout).unwrap().is_none());
        assert!(reader.advance(&mut &frame[5..13]).unwrap().is_none());
        assert!(reader.advance(&mut &frame[13..14]).unwrap().is_none());
        assert!(reader.advance(&mut timeout).unwrap().is_none());
        assert_eq!(
            reader.advance(&mut &frame[14..]).unwrap(),
            Some((41, 8, vec![4, 0])),
        );
        assert_eq!(reader.packet_type(), 1);
    }

    struct Timeout;

    impl Read for Timeout {
        fn read(&mut self, _: &mut [u8]) -> io::Result<usize> {
            Err(ErrorKind::TimedOut.into())
        }
    }
}

pub fn send(w: &mut impl Write, p: &Packet) -> Result<()> {
    let mut h = [0; 16];
    h[0] = p.kind;
    h[1..3].copy_from_slice(&p.id.to_le_bytes());
    h[3..7].copy_from_slice(&(u32::try_from(16 + p.body.len())?).to_le_bytes());
    h[11..15].copy_from_slice(&crc(&p.body).to_le_bytes());
    w.write_all(&h)?;
    w.write_all(&p.body)?;
    Ok(())
}
pub fn checked(b: &[u8], len: usize) -> Result<&[u8]> {
    ensure!(b.len() == len || b.len() == len + 4, "command size");
    if b.len() > len {
        let d = md5::compute(&b[..len]).0;
        ensure!(
            b[len..]
                == [
                    d[0] ^ d[8] ^ d[10] ^ d[13] ^ 129,
                    d[1] ^ d[5] ^ d[9] ^ d[12] ^ 120,
                    d[2] ^ d[4] ^ d[6] ^ d[14] ^ 26,
                    d[3] ^ d[7] ^ d[11] ^ d[15] ^ 191
                ],
            "command digest"
        )
    }
    Ok(&b[..len])
}
