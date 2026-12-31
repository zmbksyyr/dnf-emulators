//! 已授权雾神团战的首房加载与离场离线入口。
mod costs;
pub(crate) use costs::CostSource;
pub use costs::{Recruitment, query_cost};
use anyhow::{Result, bail, ensure};
use resources::dungeons::advanced::asrahan::Room;
use wire::{Packet, a, solo::EntryRequest};

pub use game::dungeons::asrahan::{Loading, Phase, PresentRoom, RaidAuthorization};

/// 调用方必须已经提交对应团战的入图状态，并由服务器保留本轮 Loading。
pub fn bind(
    room: &Room,
    authority: &RaidAuthorization,
    present: PresentRoom,
    selected: &[u8],
) -> Result<Loading> {
    let request = EntryRequest::parse(selected)?;
    ensure!(
        request.dungeon == present.room.dungeon
            && request.difficulty == present.room.difficulty
            && request.quest == 0,
        "雾神入图请求与已授权房间不符"
    );
    Loading::bind(room, authority, present)
}

pub struct Outcome {
    pub ack: Packet,
    /// 调用方提交实际离团与城镇状态后再发送回执。
    pub return_to: Option<(u32, u32)>,
}

/// 仅处理已证加载/放弃命令。ACK 成功前同时校验当前团授权、会话和原入图记录。
/// 调用方只在同一份候选状态上操作。退出后若城镇事务未提交，须丢弃候选和回执。
pub fn handle(
    loading: &mut Loading,
    authority: &mut RaidAuthorization,
    present: PresentRoom,
    op: u16,
    body: &[u8],
) -> Result<Outcome> {
    let return_to = match op {
        37 => {
            ensure!(body == [0; 8], "雾神通用加载正文与已证格式不符");
            loading.general_loaded(authority, present)?;
            None
        }
        2187 => {
            ensure!(body.is_empty(), "雾神专用请求正文必须为空");
            loading.special_loaded(authority, present)?;
            None
        }
        42 => {
            ensure!(body.is_empty(), "雾神专用请求正文必须为空");
            Some(loading.exit(authority, present)?)
        }
        _ => bail!("雾神当前未支持该请求"),
    };
    Ok(Outcome {
        ack: a(op, [1]),
        return_to,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use game::{accounts::AccountId, parties::Member};
    use resources::{
        dungeons::{
            DungeonLoader,
            advanced::asrahan::{CHANNEL, WORLD},
        },
        pvf::Archive,
    };

    #[test]
    #[ignore = "需要本版原始资源"]
    fn v50_asrahan_authorized_first_room_load_exit_and_reject_cross_run() -> Result<()> {
        let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
        let mut loader = DungeonLoader::new(&mut archive, None, None);
        let room = loader.asrahan_room(100003657)?;
        let member = Member {
            account: AccountId(1),
            character: 3,
            binding: 5,
        };
        let other = Member {
            account: AccountId(2),
            character: 4,
            binding: 6,
        };
        let present = PresentRoom {
            raid: 10,
            run: 20,
            channel: CHANNEL,
            member,
            room: room.identity(),
        };
        let mut authority = RaidAuthorization {
            raid: present.raid,
            run: present.run,
            active: true,
            channel: CHANNEL,
            world: WORLD,
            waiting: room.entrance().waiting,
            room: present.room,
            members: vec![member],
        };
        let mut selection = [0; 25];
        selection[..4].copy_from_slice(&present.room.dungeon.to_le_bytes());
        selection[4] = present.room.difficulty;
        assert!(bind(&room, &authority, present, &selection[..24]).is_err());
        let mut wrong_selection = selection;
        wrong_selection[..4].copy_from_slice(&100003667u32.to_le_bytes());
        assert!(bind(&room, &authority, present, &wrong_selection).is_err());
        wrong_selection = selection;
        wrong_selection[4] = 0;
        assert!(bind(&room, &authority, present, &wrong_selection).is_err());
        wrong_selection = selection;
        wrong_selection[16] = 1;
        assert!(bind(&room, &authority, present, &wrong_selection).is_err());
        authority.active = false;
        assert!(bind(&room, &authority, present, &selection).is_err());
        authority.active = true;
        authority.waiting.1 -= 1;
        assert!(bind(&room, &authority, present, &selection).is_err());
        authority.waiting = room.entrance().waiting;
        authority.members = vec![other];
        assert!(bind(&room, &authority, present, &selection).is_err());
        authority.members = vec![member, member];
        assert!(bind(&room, &authority, present, &selection).is_err());
        for invalid in [
            Member {
                account: AccountId(0),
                ..other
            },
            Member {
                character: 0,
                ..other
            },
            Member {
                binding: 0,
                ..other
            },
            Member {
                binding: member.binding,
                ..other
            },
        ] {
            authority.members = vec![member, invalid];
            assert!(bind(&room, &authority, present, &selection).is_err());
            authority.members = vec![invalid, member];
            assert!(
                bind(
                    &room,
                    &authority,
                    PresentRoom {
                        member: invalid,
                        ..present
                    },
                    &selection
                )
                .is_err()
            );
        }
        authority.members = vec![member];
        let mut loading = bind(&room, &authority, present, &selection)?;
        assert_eq!(loading.phase(member), Some(Phase::Entered));
        assert!(handle(&mut loading, &mut authority, present, 2187, &[]).is_err());
        assert!(handle(&mut loading, &mut authority, present, 37, &[]).is_err());
        assert!(handle(&mut loading, &mut authority, present, 37, &[1; 8]).is_err());
        assert_eq!(loading.phase(member), Some(Phase::Entered));
        let result = handle(&mut loading, &mut authority, present, 37, &[0; 8])?;
        assert_eq!((result.ack, result.return_to), (a(37, [1]), None));
        assert_eq!(loading.phase(member), Some(Phase::Loaded));
        assert!(handle(&mut loading, &mut authority, present, 2187, &[0]).is_err());
        assert_eq!(loading.phase(member), Some(Phase::Loaded));
        for wrong in [
            PresentRoom {
                raid: 11,
                ..present
            },
            PresentRoom { run: 21, ..present },
            PresentRoom {
                channel: 92,
                ..present
            },
            PresentRoom {
                member: other,
                ..present
            },
            PresentRoom {
                member: Member {
                    binding: 8,
                    ..member
                },
                ..present
            },
            PresentRoom {
                room: resources::dungeons::advanced::asrahan::RoomIdentity {
                    dungeon: 100003667,
                    ..present.room
                },
                ..present
            },
            PresentRoom {
                room: resources::dungeons::advanced::asrahan::RoomIdentity {
                    map: 100010490,
                    ..present.room
                },
                ..present
            },
            PresentRoom {
                room: resources::dungeons::advanced::asrahan::RoomIdentity {
                    maze: 1,
                    ..present.room
                },
                ..present
            },
        ] {
            assert!(handle(&mut loading, &mut authority, wrong, 2187, &[]).is_err());
            assert!(handle(&mut loading, &mut authority, wrong, 42, &[]).is_err());
        }
        authority.run += 1;
        let newer = PresentRoom {
            run: authority.run,
            ..present
        };
        assert!(handle(&mut loading, &mut authority, newer, 2187, &[]).is_err());
        authority.run = present.run;
        authority.active = false;
        assert!(handle(&mut loading, &mut authority, present, 2187, &[]).is_err());
        authority.active = true;
        assert_eq!(loading.phase(member), Some(Phase::Loaded));
        for _ in 0..2 {
            let result = handle(&mut loading, &mut authority, present, 2187, &[])?;
            assert_eq!((result.ack, result.return_to), (a(2187, [1]), None));
        }
        assert_eq!(loading.phase(member), Some(Phase::Confirmed));
        assert!(handle(&mut loading, &mut authority, present, 42, &[0]).is_err());
        // 城镇写回失败时丢弃候选。原团成员和加载状态可用于重试。
        {
            let mut candidate = loading.clone();
            let mut roster = authority.clone();
            let exit = handle(&mut candidate, &mut roster, present, 42, &[])?;
            assert_eq!(exit.return_to, Some((186, 1)));
            assert_eq!(candidate.phase(member), Some(Phase::Exited));
            assert!(!roster.active && roster.members.is_empty());
        }
        assert_eq!(loading.phase(member), Some(Phase::Confirmed));
        assert!(authority.active && authority.members == [member]);
        let result = handle(&mut loading, &mut authority, present, 42, &[])?;
        assert_eq!((result.ack, result.return_to), (a(42, [1]), Some((186, 1))));
        assert_eq!(loading.phase(member), Some(Phase::Exited));
        assert!(!authority.active && authority.members.is_empty());
        for op in [37, 2187, 42] {
            let body: &[u8] = if op == 37 { &[0; 8] } else { &[] };
            assert!(handle(&mut loading, &mut authority, present, op, body).is_err());
        }
        assert!(bind(&room, &authority, present, &selection).is_err());
        Ok(())
    }
}
