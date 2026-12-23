//! Who an actor name stands for. History records the name an agent's client gives (`claude-code`,
//! `codex`), the command's `OPENBOARD_ACTOR` (`cli` when unset), or nothing for an edit in the app;
//! this table turns that into the provider whose mark the apps show, so the apps and the command
//! agree on it.

use serde::Serialize;

/// A provider's `id` (stable, for the apps' marks and for filters) and the name people see.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
pub struct Provider {
    pub id: &'static str,
    pub name: &'static str,
}

/// An edit in the app: no actor.
pub const YOU: Provider = Provider { id: "you", name: "You" };
/// The command with no `OPENBOARD_ACTOR`.
pub const COMMAND: Provider = Provider { id: "cli", name: "Command line" };
/// A name the table doesn't know: shown under the name itself.
pub const UNKNOWN: Provider = Provider { id: "agent", name: "Agent" };

/// Each provider with how its agents' names start (lowercase). A name is matched by its start on
/// purpose: clients add their own endings (`claude-code`, `codex-cli`, `gemini-2`), and a
/// look-alike (`claudette`) counts as the provider it looks like.
const PROVIDERS: &[(Provider, &[&str])] = &[
    (Provider { id: "claude", name: "Claude" }, &["claude", "anthropic"]),
    (Provider { id: "openai", name: "OpenAI" }, &["codex", "gpt", "chatgpt", "openai"]),
    (Provider { id: "gemini", name: "Gemini" }, &["gemini", "google", "jules"]),
    (Provider { id: "deepseek", name: "DeepSeek" }, &["deepseek"]),
    (Provider { id: "grok", name: "Grok" }, &["grok", "xai"]),
    (Provider { id: "mistral", name: "Mistral" }, &["mistral", "codestral", "devstral"]),
    (Provider { id: "qwen", name: "Qwen" }, &["qwen"]),
    (Provider { id: "copilot", name: "GitHub Copilot" }, &["copilot", "github-copilot"]),
    (Provider { id: "cursor", name: "Cursor" }, &["cursor"]),
];

/// The provider an actor name stands for, whatever its case.
pub fn provider(actor: &str) -> Provider {
    let actor = actor.trim().to_lowercase();
    match actor.as_str() {
        "" => YOU,
        "cli" => COMMAND,
        _ => PROVIDERS
            .iter()
            .find(|(_, starts)| starts.iter().any(|start| actor.starts_with(start)))
            .map_or(UNKNOWN, |(provider, _)| *provider),
    }
}

/// Whether `actor` is who a filter asks for (`--created-by claude`): the same name, or an agent of
/// the provider the filter names (`claude` finds `claude-code`, `openai` and `gpt` find `codex`).
/// `you` asks for edits in the app.
pub fn matches(actor: &str, wanted: &str) -> bool {
    let (actor, wanted) = (actor.trim().to_lowercase(), wanted.trim().to_lowercase());
    if actor == wanted || (actor.is_empty() && wanted == YOU.id) {
        return true;
    }
    let asked = PROVIDERS
        .iter()
        .map(|(provider, _)| *provider)
        .find(|provider| provider.id == wanted || provider.name.to_lowercase() == wanted)
        .unwrap_or_else(|| provider(&wanted));
    asked != UNKNOWN && asked != YOU && asked != COMMAND && provider(&actor) == asked
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn every_name_in_the_table_maps_to_its_provider_whatever_the_case() {
        for (expected, starts) in PROVIDERS {
            for start in *starts {
                assert_eq!(provider(start), *expected, "{start}");
                assert_eq!(provider(&start.to_uppercase()), *expected, "{start} in capitals");
                assert_eq!(provider(&format!("{start}-code")), *expected, "{start} with an ending");
            }
        }
        assert_eq!(provider("Claude-Code").name, "Claude");
        assert_eq!(provider("CODEX").name, "OpenAI");
        assert_eq!(provider("github-copilot").id, "copilot");
        // By the start of the name, on purpose.
        assert_eq!(provider("claudette").id, "claude");
        // Not by a name inside it.
        assert_eq!(provider("my-claude-bot"), UNKNOWN);
        assert_eq!(provider("my-bot"), UNKNOWN);
        assert_eq!(provider(""), YOU);
        assert_eq!(provider("  "), YOU);
        assert_eq!(provider("cli"), COMMAND);
        assert_eq!(provider("CLI"), COMMAND);
        assert_eq!(provider("client-x"), UNKNOWN);
    }

    #[test]
    fn a_filter_finds_a_name_or_every_agent_of_a_provider() {
        assert!(matches("claude-code", "claude"));
        assert!(matches("claude-code", "Claude-Code"));
        assert!(matches("codex", "openai"));
        assert!(matches("codex", "gpt"));
        assert!(matches("copilot-agent", "GitHub Copilot"));
        assert!(!matches("codex", "claude"));
        assert!(matches("my-bot", "my-bot"));
        assert!(!matches("my-bot", "my"));
        assert!(!matches("other-bot", "my-bot"));
        assert!(matches("", "you"));
        assert!(!matches("claude", "you"));
        assert!(matches("cli", "cli"));
        assert!(!matches("", "cli"));
        assert!(!matches("cli", "claude"));
    }
}
