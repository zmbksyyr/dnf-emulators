//! Isolated, synthetic Debug instances. No client, external database, or fixed ports.
#![cfg(debug_assertions)]

mod compatibility;
mod management;
mod startup;
mod support;
mod workflows;
