mod bootstrap;
mod diagnostics;
mod management;
mod network;
mod runtime;

fn main() -> anyhow::Result<()> {
    bootstrap::start()
}
