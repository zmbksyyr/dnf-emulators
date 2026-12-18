use crate::u32at;
use aes::{
    Aes128,
    cipher::{BlockEncrypt, KeyInit, generic_array::GenericArray},
};
use anyhow::{Result, ensure};
use flate2::{Compression, write::ZlibEncoder};
use std::io::{Read, Write};
const KEY: &[u8; 32] = b"0123456789abcdef0123456789abcdef";
fn encrypt(mut b: Vec<u8>) -> Result<Vec<u8>> {
    let padded = b.len().div_ceil(16) * 16;
    b.resize(padded, 0);
    let cipher = Aes128::new_from_slice(&KEY[..16]).unwrap();
    for block in b.as_chunks_mut::<16>().0 {
        cipher.encrypt_block(GenericArray::from_mut_slice(block));
    }
    let mut z = ZlibEncoder::new(vec![], Compression::default());
    z.write_all(&b)?;
    Ok(z.finish()?)
}
pub fn directory(io: &mut (impl Read + Write), host: &str, normal: u16, island: u16) -> Result<()> {
    ensure!(host.len() <= 32, "directory host too long");
    for round in 0..3 {
        let mut h = [0; 11];
        io.read_exact(&mut h)?;
        let size = u32at(&h, 2)?;
        ensure!(
            (11..=4096).contains(&size) && h[0] == 0 && h[10] == 1,
            "invalid directory frame"
        );
        let mut discard = vec![0; size as usize - 11];
        io.read_exact(&mut discard)?;
        let op = h[1];
        let body = match (round, op) {
            (0, 11) => [&[0; 4][..], KEY].concat(),
            (1.., 9) => {
                let mut script =
                    b"[server]\n1\n11 `Town Hall` 22 `[none]` 0 0 0 0 0 0 0 0 0 0 0 ``\n91 `"
                        .to_vec();
                script.extend([0xd3, 0xc4, 0xb0, 0xb5, 0xb5, 0xba]);
                script.extend(b"` 91 `[none]` 0 0 0 0 0 0 0 0 0 0 0 ``\n[/server]\n");
                encrypt(script)?
            }
            (1.., 17) => {
                let mut blob = [1u32, 1, 2]
                    .into_iter()
                    .flat_map(u32::to_le_bytes)
                    .collect::<Vec<_>>();
                for (idx, port) in [(11, normal), (91, island)] {
                    let mut row = [0; 64];
                    let id = format!("#{idx}");
                    row[..id.len()].copy_from_slice(id.as_bytes());
                    row[20..24].copy_from_slice(&100u32.to_le_bytes());
                    row[28..28 + host.len()].copy_from_slice(host.as_bytes());
                    row[60..].copy_from_slice(&u32::from(port).to_le_bytes());
                    blob.extend(row)
                }
                encrypt(blob)?
            }
            _ => anyhow::bail!("unexpected directory command"),
        };
        let mut out = [0; 11];
        out[0] = 1;
        out[1] = op + 1;
        out[2..6].copy_from_slice(&(11 + body.len() as u32).to_le_bytes());
        out[10] = 1;
        io.write_all(&out)?;
        io.write_all(&body)?;
        if op == 17 {
            return Ok(());
        }
    }
    Ok(())
}
