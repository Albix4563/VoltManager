using VoltManager.Services;

namespace VoltManager.Tests;

public sealed class WebViewFailureBindingTests
{
    [Fact]
    public void Retired_sender_is_rejected_even_when_detach_reenters_then_throws()
    {
        var old = new object();
        var replacement = new object();
        var accepted = new List<object>();
        WebViewLifecycleBinding<object>? binding = null;
        void Deliver(object sender)
        {
            if (binding!.IsCurrent(sender)) accepted.Add(sender);
        }

        // A dead COM publisher may deliver one last callback during detach, or
        // reject removal. Neither can keep this sender live or block the next core.
        using (binding = new(_ => { }, retired =>
        {
            Deliver(retired);
            throw new InvalidOperationException("synthetic disconnected publisher");
        }))
        {
            binding.Attach(old);
            Deliver(old);
            binding.Detach();
            Deliver(old);
            binding.Attach(replacement);
            Deliver(old);
            Deliver(replacement);
        }

        Deliver(replacement);
        Assert.Equal(new[] { old, replacement }, accepted);
        Assert.False(binding.IsCurrent(null));
        Assert.Null(binding.Current);
    }
}
