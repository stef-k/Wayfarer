//! Selected Rust JPEG decoder; admission and metadata authorities stay in place.
use crate::{Failure, Result};

/// Only admitted eight-bit RGB JPEGs use strict candidate decoding; recovery stays with the original codec.
pub(crate) fn jpeg_rgb(bytes: &[u8], width: u32, height: u32) -> Result<libjpeg_turbo_rs::Image> {
    use libjpeg_turbo_rs::{DecodeLimits, Decoder, PixelFormat};
    let limits = DecodeLimits {
        max_width: 8192,
        max_height: 8192,
        max_pixels: 12_000_000,
        max_memory: Some(128 * 1024 * 1024),
        ..DecodeLimits::default()
    };
    let decoded = Decoder::new_with_limits(bytes, limits)
        .map_err(jpeg_error)?
        .with_output_format(PixelFormat::Rgb)
        .decode_image()
        .map_err(jpeg_error)?;
    if decoded.precision != 8
        || (decoded.width, decoded.height) != (width as usize, height as usize)
        || decoded.data.len() != width as usize * height as usize * 3
    {
        return Err(Failure::Source);
    }
    Ok(decoded)
}

/// Decoder scratch refusal is infrastructure failure; admitted geometry has already been checked.
fn jpeg_error(error: libjpeg_turbo_rs::JpegError) -> Failure {
    match error {
        libjpeg_turbo_rs::JpegError::LimitExceeded {
            what: "estimated decode memory",
            ..
        } => Failure::Unavailable,
        _ => Failure::Source,
    }
}

/// Check framing only for mobile change evidence. The decoders own marker semantics
/// and entropy validation, but can stop successfully at the first top-level EOI.
pub(crate) fn require_single_image(bytes: &[u8]) -> Result<()> {
    let mut rest = bytes.strip_prefix(&[0xff, 0xd8]).ok_or(Failure::Source)?;
    let mut in_scan = false;
    loop {
        if in_scan {
            let next = rest
                .iter()
                .position(|&b| b == 0xff)
                .ok_or(Failure::Source)?;
            rest = &rest[next..];
        }
        // Marker prefixes may include fill bytes. Stuffed FF and restart markers
        // stay within the current scan, including in progressive images.
        rest = rest.strip_prefix(&[0xff]).ok_or(Failure::Source)?;
        while let Some(tail) = rest.strip_prefix(&[0xff]) {
            rest = tail;
        }
        let (&marker, payload) = rest.split_first().ok_or(Failure::Source)?;
        match marker {
            0x00 | 0xd0..=0xd7 if in_scan => rest = payload,
            0xd9 if payload.is_empty() => return Ok(()),
            0x00 | 0xd0..=0xd9 => return Err(Failure::Source),
            0x01 => rest = payload, // Standalone TEM.
            _ => {
                // Length includes its own two bytes. Never scan embedded thumbnails.
                let (size, _) = payload.split_first_chunk().ok_or(Failure::Source)?;
                let length = u16::from_be_bytes(*size) as usize;
                if length < 2 {
                    return Err(Failure::Source);
                }
                rest = payload.get(length..).ok_or(Failure::Source)?;
                in_scan = marker == 0xda;
            }
        }
    }
}
