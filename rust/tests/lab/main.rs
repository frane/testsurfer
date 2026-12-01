//! The lab (lab/tests/*.spec.ts), ported case by case: one small page in
//! lab/fixtures and one hard case each, run here on testsurfer for Rust.
//! The same pages run under Playwright and testsurfer for Node.
//!
//! Run with a vibesurfer that has the `locate` capability:
//! `TESTSURFER_VS=/path/to/vs cargo test --test lab`.

#[path = "../support/mod.rs"]
mod support;

mod actions;
mod assertions;
mod clock;
mod context;
mod events;
mod frames;
mod locators;
mod media;
mod network;
mod newer;

mod page;
mod parity;
mod sockets;
mod tracing;
