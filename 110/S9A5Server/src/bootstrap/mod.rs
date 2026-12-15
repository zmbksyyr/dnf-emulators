mod commands;

pub(crate) fn start() -> anyhow::Result<()> {
    let args: Vec<_> = std::env::args().skip(1).collect();
    commands::run(&args)
}
