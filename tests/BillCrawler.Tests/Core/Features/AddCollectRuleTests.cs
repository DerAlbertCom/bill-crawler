using BillCrawler.Core.Features.Rules.AddCollectRule;
using BillCrawler.Core.Shared.Classification;
using BillCrawler.Core.Shared.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace BillCrawler.Tests.Core.Features;

public class AddCollectRuleTests
{
    [Fact]
    public async Task Saves_a_rule_that_matches_the_sender_s_mails()
    {
        var store = new MemoryRules();
        var handler = new AddCollectRule.Handler(store, NullLogger<AddCollectRule.Handler>.Instance);

        var rule = await handler.HandleAsync(new AddCollectRule.Command(SenderDomain: "@q-park.com ", SubjectContains: "Übersicht der Parkvorgänge",
            DocumentType: DocumentType.Statement), CancellationToken.None);

        rule.SenderDomain.Should().Be("q-park.com");
        store.Rules.Should().ContainSingle().Subject.Should().BeSameAs(rule);
        rule.Matches(new SourceInfo("mail", "1", "noreply@mail.q-park.com", "Q-Park Übersicht der Parkvorgänge November 2026", null)).Should().BeTrue();
        rule.Matches(new SourceInfo("mail", "2", "noreply@q-park.com", "Q-Park Newsletter", null)).Should().BeFalse();
    }

    [Fact]
    public async Task A_subject_alone_is_refused()
    {
        var handler = new AddCollectRule.Handler(new MemoryRules(), NullLogger<AddCollectRule.Handler>.Instance);

        var act = () =>
            handler.HandleAsync(new AddCollectRule.Command(SubjectContains: "Übersicht"), CancellationToken.None);
        await act.Should().ThrowExactlyAsync<ArgumentException>();
    }

    private sealed class MemoryRules : ICollectRuleStore
    {
        public List<CollectRule> Rules { get; } = [];

        public Task<IReadOnlyList<CollectRule>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CollectRule>>(Rules);

        public Task SaveAsync(CollectRule rule, CancellationToken ct = default)
        {
            Rules.RemoveAll(r => r.Id == rule.Id);
            Rules.Add(rule);
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync(string id, CancellationToken ct = default) => Task.FromResult(Rules.RemoveAll(r => r.Id == id) > 0);
    }
}
