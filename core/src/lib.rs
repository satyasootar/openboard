uniffi::setup_scaffolding!();

pub mod agent;
mod analytics;
mod apply;
mod attachments;
mod canvas;
pub mod cli;
mod clock;
pub mod connector;
mod db;
mod discard;
mod error;
mod external_import;
mod feed;
pub mod ffi;
mod git;
mod home;
mod model;
mod prototype;
pub mod provider;
mod restore;
mod search;
mod store;
mod transfer;
pub mod update;

pub use analytics::{Analytics, AnalyticsModule, AnalyticsPeriod, AnalyticsProgressPart, AnalyticsSlice};
pub use attachments::Attachment;
pub use error::CoreError;
pub use git::{CommitDetails, GitCommit};
pub use home::{DeadlineGroup, Home, HomeCounts, HomeDeadline, HomeInProgress, HomeProject, HomeRecent};
pub use model::{
    AgentSession, Cycle, ItemLink, Lane, LinkKind, Module, NewProject, OutsideLink, Pin, PinKind, Priority, Project,
    TaskChange, TaskItem, TaskKind, TaskLabel, TaskStatus, ThemeMode,
};
pub use prototype::{NewFile, Prototype, PrototypeComment, PrototypeFile, PrototypeVersion, VersionChange};
pub use search::SearchResults;
pub use store::ProjectStore;
pub use transfer::{ImportMode, ImportSummary};

/// The `openboard` command, for the app's executable when it starts under that name.
#[uniffi::export]
pub fn run_command_line(arguments: Vec<String>) -> i32 {
    cli::run(arguments)
}
