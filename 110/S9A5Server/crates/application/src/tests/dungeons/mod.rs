use crate::session::Scene;
use crate::{App, Config, SoloConfig, tests::login};
use game::{inventory::AssetRepository, quests::ProgressRepository};
use wire::{Packet, a, n, u16at, u32at};

pub(crate) use native::native_route_from_v50_pvf;

mod catalog;

mod objectives;

mod tutorial;

mod rooms;

mod awakening;

mod story;

mod routes;

mod variants;

mod borderline;
mod party_mismatch;

mod pickup;

mod collection;

mod native;

mod seon;

mod settlement;

mod potion;

mod cards;

mod recovery;
