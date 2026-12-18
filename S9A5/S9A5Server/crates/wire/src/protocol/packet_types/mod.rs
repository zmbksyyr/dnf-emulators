//! 三个方向分别编号。名称只描述协议表中的条目，已接入的请求由应用层分派。

// 从同一行定义生成枚举和按编号查询的静态表。只有原名无法由标准前缀还原时才写出全名。
macro_rules! packet_types {
    (@name $prefix:literal, $variant:ident) => { concat!($prefix, stringify!($variant)) };
    (@name $prefix:literal, $variant:ident, $original:literal) => { $original };
    (
        $(#[$doc:meta])*
        $ty:ident, $prefix:literal, $end:literal;
        $($variant:ident = $id:literal $(=> $original:literal)?,)+
    ) => {
        $(#[$doc])*
        #[allow(non_camel_case_types)]
        #[derive(Clone, Copy, Debug, Eq, PartialEq)]
        #[repr(u16)]
        pub enum $ty {
            $($variant = $id,)+
        }

        static VALUES: [$ty; $end] = [$($ty::$variant,)+];
        static NAMES: [&str; $end] = [
            $(packet_types!(@name $prefix, $variant $(, $original)?),)+
        ];

        impl $ty {
            /// 客户端名称表的结束标记，不属于有效消息。
            pub const END: u16 = $end;

            /// 按本方向的协议号查表，结束标记和未知编号返回 None。
            pub fn from_id(id: u16) -> Option<Self> {
                VALUES.get(usize::from(id)).copied()
            }

            /// 包含前缀的客户端原名，保留原始拼写和大小写。
            pub fn name(self) -> &'static str {
                NAMES[self as usize]
            }
        }

        #[test]
        fn packet_numbers_are_contiguous_and_exclude_end() {
            for id in 0..$ty::END {
                assert_eq!($ty::from_id(id).unwrap() as u16, id);
            }
            assert_eq!($ty::from_id($ty::END), None);
            assert_eq!($ty::from_id(u16::MAX), None);
        }
    };
}

mod cmd;
mod noti;
mod udp;

pub use cmd::CmdPacketType;
pub use noti::NotiPacketType;
pub use udp::UdpPacketType;

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn same_number_depends_on_direction() {
        assert_eq!(CmdPacketType::from_id(1), Some(CmdPacketType::LOGIN));
        assert_eq!(
            NotiPacketType::from_id(1),
            Some(NotiPacketType::CHANNELINFO)
        );
        assert_eq!(UdpPacketType::from_id(1), Some(UdpPacketType::DUMMY_SIGNAL));
        assert_eq!(CmdPacketType::LOGIN.name(), "ENUM_CMDPACKET_LOGIN");
        assert_eq!(NotiPacketType::USERINFO.name(), "ENUM_NOTIPACKET_USERINFO");
        assert_eq!(UdpPacketType::DUMMY_SIGNAL.name(), "UDPPACKET_DUMMY_SIGNAL");
    }

    #[test]
    fn names_preserve_client_spelling() {
        assert_eq!(
            CmdPacketType::from_id(1449).unwrap().name(),
            "ENUM_CDMPACKET_QUEST_CLEAR_BY_BUTTON"
        );
        assert_eq!(
            NotiPacketType::from_id(379).unwrap().name(),
            "ENUM_NOTIPACKET_SHUTDOWN_AlARM"
        );
        assert_eq!(
            NotiPacketType::from_id(2283).unwrap().name(),
            "ENUM_NOTIPACKET_110LV_EPIC_BUFF"
        );
    }

    #[test]
    fn last_entries_match_each_table() {
        assert_eq!(CmdPacketType::DPROTO_CALLBACK as u16, 2238);
        assert_eq!(NotiPacketType::DPROTO as u16, 2585);
        assert_eq!(UdpPacketType::DPROTO as u16, 278);
        assert_eq!(CmdPacketType::END, 2239);
        assert_eq!(NotiPacketType::END, 2586);
        assert_eq!(UdpPacketType::END, 279);
    }
}
