use crate::session::{Scene, Session};
use anyhow::{Context, Result, ensure};
use resources::Catalog;
use wire::{
    Packet, a, n,
    town::{book, crystals, dungeon, map, permission, scene},
    u32at,
};
impl Session {
    pub(crate) fn training_request(
        &mut self,
        id: u16,
        op: u16,
        b: &[u8],
        c: &Catalog,
    ) -> Result<Vec<Packet>> {
        let role = self.role.clone().context("尚未绑定角色")?;
        let out = match op {
            15 if matches!(self.scene, Scene::Town | Scene::Gate) => {
                ensure!(matches!(u32at(b, 0)?, 0 | 5000), "无效修炼场");
                self.scene = Scene::Gate;
                let mut v = vec![
                    a(15, [1]),
                    permission(
                        c,
                        self.island_admitted && self.island_fame >= c.island_required_fame(0),
                    ),
                    scene(id, 1),
                ];
                v.extend(crate::projection::towns::loading());
                v
            }
            16 if self.scene == Scene::Gate => {
                ensure!(
                    b.len() == 25 && u32at(b, 0)? == 5000 && b[4] == 0,
                    "无效修炼场入场"
                );
                self.scene = Scene::Loading;
                vec![
                    a(16, [1]),
                    dungeon(5000, [0, 0], 0),
                    map(36250, [0, 0], Self::serial() as u32, None),
                ]
            }
            37 if matches!(self.scene, Scene::Loading | Scene::Training) => {
                let mut v = vec![a(37, [1])];
                if self.scene == Scene::Loading {
                    self.scene = Scene::Training;
                    v.extend([book(&role, c)?, n(30, [0; 5])])
                }
                v
            }
            38 if matches!(self.scene, Scene::Training | Scene::Island) => vec![],
            18 if matches!(self.scene, Scene::Training | Scene::Island) => vec![crystals(b)?],
            42 if matches!(self.scene, Scene::Gate | Scene::Loading | Scene::Training) => {
                self.scene = Scene::Town;
                let mut v = vec![a(op, [1]), scene(id, 0)];
                v.extend(crate::projection::towns::location(self.loc, id));
                v.extend([
                    permission(
                        c,
                        self.island_admitted && self.island_fame >= c.island_required_fame(0),
                    ),
                    book(&role, c)?,
                ]);
                v
            }
            _ => vec![],
        };
        Ok(out)
    }
}
