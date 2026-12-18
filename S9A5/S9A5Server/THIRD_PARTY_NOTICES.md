# 第三方材料与许可

自有源码采用 [GNU AGPL 第三版](LICENSE)，仅限第三版。此声明不改变依赖、数据文件或用户另行提供资源的许可。

## Rust 依赖

下表按锁文件中登记的版本和对应发布包声明的许可分组，包含开发、构建及平台特定依赖。实际编入程序的依赖随目标平台变化。链接指向原包，作者、版权声明及许可附加条件见对应包。分发编译产物前需同时核对并提供适用的通知与许可文本。

数据库使用 rusqlite 和 libsqlite3-sys 随包构建的 [SQLite](https://sqlite.org/copyright.html)。依赖版本更新后同步检查本表和各包随附的 NOTICE。

| 包声明的许可 | 包与版本 |
| --- | --- |
| `(Apache-2.0 OR MIT) AND BSD-3-Clause` | [encoding_rs 0.8.44](https://crates.io/crates/encoding_rs/0.8.44) |
| `(MIT OR Apache-2.0) AND Unicode-3.0` | [unicode-ident 1.0.27](https://crates.io/crates/unicode-ident/1.0.27) |
| `0BSD OR MIT OR Apache-2.0` | [adler2 2.0.1](https://crates.io/crates/adler2/2.0.1) |
| `Apache-2.0 OR MIT` | [multiversion_no_op 1.0.0](https://crates.io/crates/multiversion_no_op/1.0.0)、[zeroize 1.9.2](https://crates.io/crates/zeroize/1.9.2) |
| `Apache-2.0/MIT` | [md5 0.7.0](https://crates.io/crates/md5/0.7.0) |
| `BSD-2-Clause OR Apache-2.0 OR MIT` | [zerocopy 0.8.66](https://crates.io/crates/zerocopy/0.8.66)、[zerocopy-derive 0.8.66](https://crates.io/crates/zerocopy-derive/0.8.66) |
| `MIT` | [block2 0.6.2](https://crates.io/crates/block2/0.6.2)、[cfg_aliases 0.2.2](https://crates.io/crates/cfg_aliases/0.2.2)、[generic-array 0.14.7](https://crates.io/crates/generic-array/0.14.7)、[libsqlite3-sys 0.30.1](https://crates.io/crates/libsqlite3-sys/0.30.1)、[nix 0.32.0](https://crates.io/crates/nix/0.32.0)、[objc2 0.6.5](https://crates.io/crates/objc2/0.6.5) |
| `MIT` | [objc2-encode 4.1.0](https://crates.io/crates/objc2-encode/4.1.0)、[rusqlite 0.32.1](https://crates.io/crates/rusqlite/0.32.1)、[simd-adler32 0.3.10](https://crates.io/crates/simd-adler32/0.3.10)、[zmij 1.0.23](https://crates.io/crates/zmij/1.0.23) |
| `MIT OR Apache-2.0` | [aes 0.8.4](https://crates.io/crates/aes/0.8.4)、[ahash 0.8.16](https://crates.io/crates/ahash/0.8.16)、[anyhow 1.0.105](https://crates.io/crates/anyhow/1.0.105)、[bitflags 2.13.2](https://crates.io/crates/bitflags/2.13.2)、[bumpalo 3.20.4](https://crates.io/crates/bumpalo/3.20.4)、[cc 1.13.0](https://crates.io/crates/cc/1.13.0) |
| `MIT OR Apache-2.0` | [cfg-if 1.0.5](https://crates.io/crates/cfg-if/1.0.5)、[cipher 0.4.4](https://crates.io/crates/cipher/0.4.4)、[cpufeatures 0.2.17](https://crates.io/crates/cpufeatures/0.2.17)、[crc32fast 1.5.6](https://crates.io/crates/crc32fast/1.5.6)、[crypto-common 0.1.7](https://crates.io/crates/crypto-common/0.1.7)、[ctrlc 3.5.4](https://crates.io/crates/ctrlc/3.5.4) |
| `MIT OR Apache-2.0` | [find-msvc-tools 0.1.17](https://crates.io/crates/find-msvc-tools/0.1.17)、[flate2 1.1.11](https://crates.io/crates/flate2/1.1.11)、[getrandom 0.4.3](https://crates.io/crates/getrandom/0.4.3)、[hashbrown 0.14.5](https://crates.io/crates/hashbrown/0.14.5)、[hashlink 0.9.1](https://crates.io/crates/hashlink/0.9.1)、[hex 0.4.3](https://crates.io/crates/hex/0.4.3) |
| `MIT OR Apache-2.0` | [inout 0.1.4](https://crates.io/crates/inout/0.1.4)、[itoa 1.0.19](https://crates.io/crates/itoa/1.0.19)、[js-sys 0.3.107](https://crates.io/crates/js-sys/0.3.107)、[libc 0.2.191](https://crates.io/crates/libc/0.2.191)、[once_cell 1.21.4](https://crates.io/crates/once_cell/1.21.4)、[pkg-config 0.3.34](https://crates.io/crates/pkg-config/0.3.34) |
| `MIT OR Apache-2.0` | [proc-macro2 1.0.107](https://crates.io/crates/proc-macro2/1.0.107)、[quote 1.0.47](https://crates.io/crates/quote/1.0.47)、[rustversion 1.0.23](https://crates.io/crates/rustversion/1.0.23)、[scopeguard 1.2.0](https://crates.io/crates/scopeguard/1.2.0)、[serde 1.0.229](https://crates.io/crates/serde/1.0.229)、[serde_core 1.0.229](https://crates.io/crates/serde_core/1.0.229) |
| `MIT OR Apache-2.0` | [serde_derive 1.0.229](https://crates.io/crates/serde_derive/1.0.229)、[serde_json 1.0.154](https://crates.io/crates/serde_json/1.0.154)、[shlex 2.0.1](https://crates.io/crates/shlex/2.0.1)、[simdutf8 0.1.5](https://crates.io/crates/simdutf8/0.1.5)、[smallvec 1.16.6](https://crates.io/crates/smallvec/1.16.6)、[syn 2.0.119](https://crates.io/crates/syn/2.0.119) |
| `MIT OR Apache-2.0` | [syn 3.0.10](https://crates.io/crates/syn/3.0.10)、[typenum 1.20.1](https://crates.io/crates/typenum/1.20.1)、[wasm-bindgen 0.2.130](https://crates.io/crates/wasm-bindgen/0.2.130)、[wasm-bindgen-macro 0.2.130](https://crates.io/crates/wasm-bindgen-macro/0.2.130)、[wasm-bindgen-macro-support 0.2.130](https://crates.io/crates/wasm-bindgen-macro-support/0.2.130)、[wasm-bindgen-shared 0.2.130](https://crates.io/crates/wasm-bindgen-shared/0.2.130) |
| `MIT OR Apache-2.0` | [windows-link 0.2.1](https://crates.io/crates/windows-link/0.2.1)、[windows-sys 0.61.2](https://crates.io/crates/windows-sys/0.61.2) |
| `MIT OR Apache-2.0 OR LGPL-2.1-or-later` | [r-efi 6.0.0](https://crates.io/crates/r-efi/6.0.0) |
| `MIT OR Zlib OR Apache-2.0` | [miniz_oxide 0.9.1](https://crates.io/crates/miniz_oxide/0.9.1) |
| `MIT/Apache-2.0` | [core_detect 1.0.0](https://crates.io/crates/core_detect/1.0.0)、[fallible-iterator 0.3.0](https://crates.io/crates/fallible-iterator/0.3.0)、[fallible-streaming-iterator 0.1.9](https://crates.io/crates/fallible-streaming-iterator/0.1.9)、[vcpkg 0.2.15](https://crates.io/crates/vcpkg/0.2.15)、[version_check 0.9.5](https://crates.io/crates/version_check/0.9.5) |
| `Unlicense OR MIT` | [memchr 2.8.3](https://crates.io/crates/memchr/2.8.3) |
| `Zlib` | [zlib-rs 0.6.9](https://crates.io/crates/zlib-rs/0.6.9) |
| `Zlib OR Apache-2.0 OR MIT` | [dispatch2 0.3.1](https://crates.io/crates/dispatch2/0.3.1) |

## 数据与样例

- 程序读取用户自行提供的游戏资源。仓库不包含完整游戏归档、游戏客户端、真实玩家库和运行日志。
- [包类型枚举](文档/协议/包类型.md)记录雾神版本客户端的协议编号和标识符，用于消息识别和兼容性核对。分发时与其他协议材料一同复核。
- 资源读取用的固定表、协议模板、物品词条映射和调试目录单独审查。文件可用于本地验证不代表已取得对外分发许可。未完成来源和分发范围核对前，候选仓和包含这些材料的产物仅限内部使用。
- 贡献测试样例时请提供构造方法和独立的预期结果。请勿提交原始会话数据、密钥或存档。
