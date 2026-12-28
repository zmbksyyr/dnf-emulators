package embedded

// 内嵌清单：**包根相对路径**（正斜杠）→ 内容 sha256。
//
// 路径为什么从 `work/dfo-lan/` 开始：这批文件在整合包里的落点就是
// `server/work/dfo-lan/{configs,cmd/wireprobe/testdata,runtime}/**` —— 与发布清单里
// server-bin / server-configs 两个包的 target（`server/work/dfo-lan`）一致。
// 释放时拼 `<包根>\server\` + 本表的相对路径，落点才能与网关读的绝对路径对上。
//
// 这一份是**漂移告警**：发布时把服务端仓库的这三批文件整份复制到 files/work/dfo-lan/ 下，
// 任何一边被替换而另一边忘了同步（或复制过程中被工具改过行尾/编码），`embedded_test.go` 的
// `TestManifestMatchesEmbedded` 会点名报出来。改内嵌内容就必须同步改这里的哈希。
// （这里原先写的是 `manifest_test.go` —— 那个文件从来不存在，注释指错地方比不写更坏：
// 照着它去改的人会改一个不存在的测试，还以为自己把门禁过上了。）
//
// 维护方式：复制完 files/ 之后按 `Get-ChildItem -Recurse -File | Sort-Object FullName`
// 逐个算 sha256（小写）重列本表，并把 SourceBaseline 一起改成服务端仓库那一笔提交。
//
// **收哪些文件**（2026-10-07 定，`TestEmbeddedTestdataSetIsRuntimeOnly` 钉住）：
// `configs/**` 与 `runtime/*.bin` 整份抄（服务端 profile 与网关 fixture 都按名字读它们）；
// `cmd/wireprobe/testdata/**` **只抄服务端非测试代码点名的那四份**，不整份抄。
// 因为释放规则是"盘上已有的一律不动"，多嵌一份只有 `go test` 用得着的捕获件，
// 就是给每次启动多加一条**永远消不掉**的告警 —— 那些捕获件跟着服务端参数集重生成，
// 内置那份只会越落越远。代价说清楚：玩家的包里没有那几份，所以玩家机上跑不了服务端的测试；
// 开发机要跑，直接去服务端仓跑（那份本来就是权威）。
var manifest = map[string]string{
	"work/dfo-lan/cmd/wireprobe/testdata/login-normal22.bin": "ccdbcd9604fd7e00d953403d5ad929acb76d49a1d4e82b89ce4027319ed8efd5",
	"work/dfo-lan/cmd/wireprobe/testdata/select-parser-probe.json": "2920d66025ebd541d5c9e09cf9bffd4a7915e955760823c9bd90febcd0d3165c",
	"work/dfo-lan/cmd/wireprobe/testdata/select-world-probe.json": "258133949857437b334b92788dbb7c60989ed119fcbb8e9e6f96c81d66aa4c3e",
	"work/dfo-lan/cmd/wireprobe/testdata/town-entry-probe.json": "fbfc5394f141c786aca14616d6b58480de46adbe8564a85a71400f5c3abc65dc",
	"work/dfo-lan/configs/account-options.current35.json": "19d819614560564924ea89e7517d471f5dd6afe98a6509967c1eecb9d69a438e",
	"work/dfo-lan/configs/apocalypse.generated.json": "cb7a733a214c6c1ee97fbaabbddbe9985fd8ff2c4ff1bd5df8eb19b09e092b99",
	"work/dfo-lan/configs/attunement-rewards.generated.json": "96b594d158a6ad452effffb60944890e8b5868cb8386ae20d4cf4b0da6246f0c",
	"work/dfo-lan/configs/boxes.json": "02e4cb69580e89f444175e1bda467bdcd6be711d7a49566120bcba0b408725db",
	"work/dfo-lan/configs/cards.compat90.json": "fc4a3af5e51e6b4658c5af5648d10a6f129c8e023628c19ae234548410215142",
	"work/dfo-lan/configs/channel.local28.json": "bfce56713ad8f81ab970e61481b6393f2e4454dff901fec7dbf5da2487472d84",
	"work/dfo-lan/configs/channel.local31.json": "d4abdc22ff922bd3b33c874b2231bd9b5c75a58316c7edf7fc1d2f70b0db6110",
	"work/dfo-lan/configs/channel.local32.json": "855f1f7dd518d500b7e0d3d1f985513b72eb5567419e458fff2744c689c714b5",
	"work/dfo-lan/configs/channel.local34.json": "cc5c2b1b656dddddb2ccde914c95c6495bce85818732cc6645d89b4d2c30fd5e",
	"work/dfo-lan/configs/channel.local35.json": "4c9a125d93bfeaa592dc133eb7a86ecb536f781dc525b17d2955398226141fd9",
	"work/dfo-lan/configs/character-probe.json": "57ad6a20a9513669940f7e4cc24994b2cf0e81a3b454cf3cb6cade5ec42ffd41",
	"work/dfo-lan/configs/character-rules.odyssey-release.json": "07800018685084ecf7f46621225dba43f6c75a345cbf81b26f1bb16c25440a29",
	"work/dfo-lan/configs/characters.alljobs-pilot.json": "3aa96ad54d3ed5875419f91fe15d72f26a9e4b7019d48b6384b56d76777f8021",
	"work/dfo-lan/configs/characters.auto-skills-candidate.json": "f7c5d6f8de78a75119e3b30867033c82558fd44b063357f20a5f8d62b2894e19",
	"work/dfo-lan/configs/characters.awakening-candidate.json": "5b71fc40fe47259e576d41ab438086e6826e1e170d3dc3fa6f596cad708949eb",
	"work/dfo-lan/configs/characters.generated.json": "e1e9af0e54bcb632b9a5197953280b0280c8f76682f96ae9c3f42a7da7e1789e",
	"work/dfo-lan/configs/characters.next25.json": "a0736741dc3b86cf70ee8a8445a306e095be7acec2b05745cca23945629aa1df",
	"work/dfo-lan/configs/characters.skycastle-release.json": "2b35f7b6fc75484a8644539c96b2c3af05b183e0604ee67512cb16eb86f8473c",
	"work/dfo-lan/configs/characters.swordmaster-pilot.json": "4e3cbfecbb3d959564921141d6c3e4818785ae2551bee3759aa1f9adfc10ef0c",
	"work/dfo-lan/configs/clear-cube-source.json": "2d918c97e232526f782736c11ade0d9279e3862f6da16be1ef6ab795e894a7a9",
	"work/dfo-lan/configs/drop.compat90.json": "258bbff60462e8e627cf4df3349f0c61bb6584bccc62f8ef180456246cd093f1",
	"work/dfo-lan/configs/drop.current36.json": "e5e9978e46d6dfa68b9ed0fca1ad739d4140db634d93807a8fb7f87947902c8e",
	"work/dfo-lan/configs/dungeons.layer-revisits.json": "b86c875bc9be1cc6c513d5c51587aaac2dcca48c0a645a41d5e3aceda6285a90",
	"work/dfo-lan/configs/dungeons.maze-chance-rates.json": "089bd1336eb983e9beb3cd3830871baa746d7b647a3cd4b6767abc18059e3762",
	"work/dfo-lan/configs/dungeons.training-room.json": "b08844e0ab00b22714f1ae052266f83fb9fe3046dffaedbcc4ac3906c81fb212",
	"work/dfo-lan/configs/equipment.current35.json": "f76fb05c289f2b9ad3a22f7b893633892eb9f843ac19cc9cdabd7b307b5f9fd1",
	"work/dfo-lan/configs/equipment.current37.json": "960b6ad247f91d2d6334f08638e114fa34b16dd234c73d095d249505204d8f10",
	"work/dfo-lan/configs/equipment-create-cost.generated.json": "5546f6d3c64a80c53339f6614c8554946cc0782a57466b8e147dd77d301f73fe",
	"work/dfo-lan/configs/equipment-journal.generated.json": "1ed97ead90e4f92c10630be82f38807969dedacd4fdad33b39b3f1fb496ea1cf",
	"work/dfo-lan/configs/equipment-knight-shield.full-candidate.json": "04da90010dad23c7241946dc6c4d69a359769ec45666b477ea762e02e6f92c61",
	"work/dfo-lan/configs/equipment-wear.current35.json": "5e79abc9153525764ec61aa8398442b809a98b18cb6601b3989d63291f68c192",
	"work/dfo-lan/configs/equipment-wear.full-candidate.json": "5da75035718b76f91c8cd909f210473aaa782570dd443e55aaabb43aa715163c",
	"work/dfo-lan/configs/experience.compat90.json": "aa8996abb391e44fcf7130072b7ced3bb460c597fd85f58e76dea70e2c127daf",
	"work/dfo-lan/configs/fatigue-probe.json": "97a2fb129310eff4b1132765108c6f7a1db1c2361a844846d50589ede10c2ef1",
	"work/dfo-lan/configs/inventory.compat90.json": "29377c73dbe8596c70881e24a5c191d362eec2488259036333db0a0126682c5c",
	"work/dfo-lan/configs/inventory.current37.json": "05fe82e2e8fea34f4f6562171ecba08039600fd5dc913910aa1bce367c52ccf5",
	"work/dfo-lan/configs/inventory.next29.json": "0315085b85fda583c52d49ab37bd33399a0d10de4027114b2c8eb435ea601710",
	"work/dfo-lan/configs/itemshop-candidate.json": "c0448fa15c81c68ae841863583449c05629add6ceddcf6e98ba14b2e081a002f",
	"work/dfo-lan/configs/legion-contents.generated.json": "b6f4c7df9f32d09ed006c834dd8d8c039d58350959ab095dc0ceeed5b9a9248f",
	"work/dfo-lan/configs/loot.next25.json": "4c6e4409716d2f7ec41bc45e615f87e5c9be0996f3cfeef18f6bd75192a9084c",
	"work/dfo-lan/configs/oath-grades.json": "416f7ec0ccfcd652f63cd95d1569697828559ad8ff7c7f5e7836f6d855c39423",
	"work/dfo-lan/configs/odyssey-chapter-drop-release.json": "2463d3085e92b75420c27f89171856c62c63791fb2a0df5114c486db27d02441",
	"work/dfo-lan/configs/odyssey-chapters-release.json": "2404c1760de55cc4d2379f83ac452c7b1120ae9f058c3745c6e096b9311eef8b",
	"work/dfo-lan/configs/odyssey-completion-rewards.json": "2ba6319a591b03ba3ff94000332599170776216c096d36df00bb7fe0900c5c80",
	"work/dfo-lan/configs/odyssey-currency.json": "0d85c32275c48c1b829d0a29944608601e30fb2b2b5234654a6df084ba964000",
	"work/dfo-lan/configs/odyssey-growth-release.json": "1b32a855c516ca9ff1521362de6e33234bd680c7b12ef2923893a37dce2d9211",
	"work/dfo-lan/configs/odyssey-weapon-box-release.json": "387051dfc7e9d9963ad42db6be05c609669646e4efc4acdd21b65cd820bcdc37",
	"work/dfo-lan/configs/pvf-box-policy.json": "5f00fe6c83991c2b513a9f36a638528bd00f2cc732a0d05dc896cf5f189f09ac",
	"work/dfo-lan/configs/pvf-character-policy.json": "723b21c5fb2e64e16d8183162ad967423f2744dad2003db3673dca0d7931e9a4",
	"work/dfo-lan/configs/pvf-default.json": "53dc59f87ffca21aa4dbdc242fcf5f442c9cdda9f0c3eb370ef69a84718764be",
	"work/dfo-lan/configs/pvf-drop-policy.json": "ef0e54ef8e5d8bbbef4d7b1898419731abe59bdd47afcfa7aa4062196a8c1069",
	"work/dfo-lan/configs/pvf-enhancement-policy.json": "43937e30f7fb6e5ec258a234a3c3078de70baecbf6c5420b58f1b14641675024",
	"work/dfo-lan/configs/pvf-item-shop-policy.json": "6a5d2a37b5992418a9ff2a29ba22f4a2828c42314eaacee9943e649ebb264336",
	"work/dfo-lan/configs/pvf-layer-revisit-policy.json": "b685c1463495345ba59abaa12bd121455da0fa86a4a3317d04708720e3fd7b59",
	"work/dfo-lan/configs/pvf-mine-policy.json": "b0717f9c59fe4d5c7a117dfb864f11d6571d9a67d1f3160aa7266c85cec58eac",
	"work/dfo-lan/configs/pvf-odyssey-policy.json": "65ea48c9d5520aa2abb55aef1a3be4a341a23cb0e86198fd560fcd0194609f8d",
	"work/dfo-lan/configs/pvf-reward-policy.json": "9f7635cdaf5c6ca7507e9e48494f7f7771d175dd2fd701a2bff5dd1d45d7a808",
	"work/dfo-lan/configs/pvf-scene-policy.json": "4be1e798a97d9e64beb00b73ae2beb9b9a1981141c01de41e84a8e9fe9fe635c",
	"work/dfo-lan/configs/pvf-script-warp-policy.json": "e528d1c8ca8e4b63aa8f7fe897f1cd0546b8529ef2ccc985efb07fe66a449326",
	"work/dfo-lan/configs/pvf-vault-policy.json": "a5c94dd741ddaa13148b0cf0bd5cd1f8dbbf7a18b848804dffbda4964dabd4fc",
	"work/dfo-lan/configs/randomoption.current37.json": "a76bff2f2ac9b9b9d65385772043e1337903b92d5fe2b72b89386a2bd621af4d",
	"work/dfo-lan/configs/README.md": "aae01de93b9538d057c4e7ee9c05813de2720bbfe5b3436344b8da2a20bbfa74",
	"work/dfo-lan/configs/refine.json": "fb1ff74cbe39d024d0faa172144ee12f26277a69d75ac2933e129b28606dff3a",
	"work/dfo-lan/configs/tutorial-dungeons.current36.json": "d63eba3020575912b4ba0db95a6fcb3f6d7bf9edaa2dfb9fe4c72a7a7ce845dd",
	"work/dfo-lan/configs/tutorial-routes.current35.json": "0add2f5d04281d16b42c3f636fbc8c7b35ec7c1f9a32057d49fa906c21195cdd",
	"work/dfo-lan/configs/vault.generated.json": "3ba86a1eeb09f2ce04570a66ed7c57f04442024918af9bfcb691716ff009cbea",
	"work/dfo-lan/configs/world-probe.json": "599d31403c8673a098834d55fdcff8d101b3228da77e149ab872c33df41a644f",
	"work/dfo-lan/runtime/characters_ok.bin": "05b5d4c782a570f24f1aed86ff9acdfaecbe9eb3c60934889559e974ef57bbf6",
	"work/dfo-lan/runtime/login_ok.bin": "4e663d03d49e5ab1532ec89a2ba971102b978bcf3e93759a0d3cb80961a154fe",
	"work/dfo-lan/runtime/name_ok.bin": "08f459bcd673dde485a537fe32c60417efe1f7ca66b8275dea31ca19648bfdde",
	"work/dfo-lan/runtime/precheck_ok.bin": "99b9edf6b4bd909ed196e70396050e5cf621a7b475bdec35e21d9c758b878853",
}

// SourceBaseline 是这批内嵌文件**抄自服务端仓库的哪一笔提交**（短 SHA）。
//
// 为什么必须有：释放规则是"盘上已存在的一律不动"（保护玩家改过的配置，2026-10-05 有过事故），
// 于是内嵌快照必然随服务端更新而变旧。没有来源标记时，日志只能说"已存在且与内置版本不同"，
// 而这句话背后有两种**完全相反**的原因：玩家自己改过配置（该保住），或我们的快照过期了
// （该刷新内嵌）。现场 2026-10-06 是第二种：boostup662（MR 159）之后盘上
// `configs/pvf-default.json` 的 DFO_PVF_CATALOGS 多了 `boostup` 域，内嵌那份没有 ——
// 新装机器会**静默少一个内容域**（网关自己写着"缺该域时本开关自动降级为关并记 warning"）。
//
// 记下来源之后，日志才说得出"内置那份是 8e6c6bab 之前抄的"，以后也才谈得上自动追平：
// 分不清来源就自动覆盖，等于拿玩家的配置赌运气。
//
// 动 files/ 必须同时动这里 —— 两个一起才构成"这份快照是谁、从哪来"。
const SourceBaseline = "8e6c6bab"

// SkippedExistingNote 是"盘上已有、与内置不同，所以保持原样"时跟在后面的那句说明。
//
// 只有**显式动作**（cmd/launcher --release-embedded）逐文件用得到它；启动路径改成一行汇总
// （见 internal/prebuilt 的 releaseEmbeddedInto），但它仍单独带 SourceBaseline，两处说的是同一件事。
// 抽成函数而不是写两遍字面量：一处改了说法另一处没改，读日志的人就没法判断哪个才是准的。
func SkippedExistingNote() string {
	return "内置那份抄自服务端 " + SourceBaseline +
		"；若盘上已是更新的服务端源码，该刷新的是内置快照（internal/embedded/files 与 manifest.go 的哈希），不是你的配置"
}
