use crate::Role;
use resources::{Catalog, TownSpawn};

impl Role {
    pub fn town_spawn(&self, catalog: &Catalog) -> Option<TownSpawn> {
        self.last_town.or(catalog.starting_town)
    }

    pub fn remember_town(&mut self, position: TownSpawn) {
        self.last_town = Some(position);
    }
}
