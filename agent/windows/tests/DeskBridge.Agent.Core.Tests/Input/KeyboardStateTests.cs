using DeskBridge.Agent.Core.Input;
using Xunit;

namespace DeskBridge.Agent.Core.Tests.Input;

public class KeyboardStateTests
{
    private static PhysicalKey K(string code)
    {
        Assert.True(KeyCodes.TryGet(code, out PhysicalKey key), code);
        return key;
    }

    private static KeyEvent Down(string code) => new(code, K(code), true);

    private static KeyEvent Up(string code) => new(code, K(code), false);

    private static KeyStroke D(string code) => KeyStroke.Down(K(code));

    private static KeyStroke U(string code) => KeyStroke.Up(K(code));

    private static readonly KeyStroke MaskDown = KeyStroke.Down(KeyboardState.MenuMaskKey);
    private static readonly KeyStroke MaskUp = KeyStroke.Up(KeyboardState.MenuMaskKey);

    [Fact]
    public void Downs_and_ups_are_injected_and_tracked()
    {
        var state = new KeyboardState();

        KeyboardPlan down = state.Apply(Down("KeyA"));
        Assert.Equal(new[] { D("KeyA") }, down.Strokes);
        Assert.Equal(KeyboardAction.None, down.Action);
        Assert.Equal(new[] { K("KeyA") }, state.Held);

        Assert.Equal(new[] { U("KeyA") }, state.Apply(Up("KeyA")).Strokes);
        Assert.Empty(state.Held);
    }

    [Fact]
    public void Repeated_downs_are_injected_again_but_held_once()
    {
        var state = new KeyboardState();
        state.Apply(Down("Backspace"));
        Assert.Equal(new[] { D("Backspace") }, state.Apply(Down("Backspace")).Strokes);
        Assert.Equal(new[] { D("Backspace") }, state.Apply(Down("Backspace")).Strokes);

        Assert.Single(state.Held);
        Assert.Equal(new[] { U("Backspace") }, state.ReleaseAll());
    }

    [Fact]
    public void An_up_for_a_key_that_is_not_held_injects_nothing()
    {
        var state = new KeyboardState();
        Assert.Empty(state.Apply(Up("KeyQ")).Strokes);

        state.Apply(Down("KeyQ"));
        state.Apply(Up("KeyQ"));
        Assert.Empty(state.Apply(Up("KeyQ")).Strokes);
        Assert.Empty(state.Held);
    }

    [Fact]
    public void Left_and_right_modifiers_are_tracked_separately()
    {
        var state = new KeyboardState();
        state.Apply(Down("ControlLeft"));
        state.Apply(Down("ControlRight"));
        Assert.Equal(new[] { U("ControlLeft") }, state.Apply(Up("ControlLeft")).Strokes);
        Assert.Equal(new[] { K("ControlRight") }, state.Held);
    }

    [Fact]
    public void Release_all_releases_other_keys_before_modifiers()
    {
        var state = new KeyboardState();
        state.Apply(Down("ShiftLeft"));
        state.Apply(Down("ControlRight"));
        state.Apply(Down("ArrowLeft"));
        state.Apply(Down("KeyZ"));

        Assert.Equal(new[] { U("ArrowLeft"), U("KeyZ"), U("ShiftLeft"), U("ControlRight") }, state.ReleaseAll());
        Assert.Empty(state.Held);
        Assert.Empty(state.ReleaseAll());
    }

    [Fact]
    public void Release_all_with_nothing_held_injects_nothing()
    {
        Assert.Empty(new KeyboardState().ReleaseAll());
    }

    [Theory]
    [InlineData("MetaLeft")]
    [InlineData("AltLeft")]
    [InlineData("AltRight")]
    public void Release_all_masks_a_lone_win_or_alt_so_no_menu_opens(string code)
    {
        var state = new KeyboardState();
        state.Apply(Down("KeyX"));
        state.Apply(Down(code));

        Assert.Equal(new[] { U("KeyX"), MaskDown, MaskUp, U(code) }, state.ReleaseAll());
    }

    [Fact]
    public void Release_all_does_not_mask_ctrl_or_shift()
    {
        var state = new KeyboardState();
        state.Apply(Down("ControlLeft"));
        state.Apply(Down("ShiftRight"));
        Assert.Equal(new[] { U("ControlLeft"), U("ShiftRight") }, state.ReleaseAll());
    }

    [Fact]
    public void A_controller_win_tap_is_not_masked()
    {
        // A deliberate Win press from a physical keyboard should open Start as usual.
        var state = new KeyboardState();
        Assert.Equal(new[] { D("MetaLeft") }, state.Apply(Down("MetaLeft")).Strokes);
        Assert.Equal(new[] { U("MetaLeft") }, state.Apply(Up("MetaLeft")).Strokes);
    }

    [Theory]
    [InlineData("MetaLeft")]
    [InlineData("MetaRight")]
    public void Win_l_locks_instead_of_typing_l_and_releases_win(string win)
    {
        var state = new KeyboardState();
        state.Apply(Down(win));

        KeyboardPlan plan = state.Apply(Down("KeyL"));
        Assert.Equal(KeyboardAction.LockWorkstation, plan.Action);
        Assert.Equal(new[] { MaskDown, MaskUp, U(win) }, plan.Strokes);
        Assert.Empty(state.Held);

        // The L repeat and up and the controller's later Win up are all dropped.
        Assert.Equal(KeyboardPlan.Nothing, state.Apply(Down("KeyL")));
        Assert.Empty(state.Apply(Up("KeyL")).Strokes);
        Assert.Empty(state.Apply(Up(win)).Strokes);
    }

    [Fact]
    public void L_without_win_is_typed()
    {
        var state = new KeyboardState();
        state.Apply(Down("ControlLeft"));
        KeyboardPlan plan = state.Apply(Down("KeyL"));
        Assert.Equal(KeyboardAction.None, plan.Action);
        Assert.Equal(new[] { D("KeyL") }, plan.Strokes);
    }

    [Fact]
    public void Release_win_for_lock_from_a_chord_masks_and_releases_the_held_win()
    {
        // The controller sends Win+L from a physical keyboard as a chord while Win is held through key events.
        var state = new KeyboardState();
        state.Apply(Down("MetaLeft"));

        Assert.Equal(new[] { MaskDown, MaskUp, U("MetaLeft") }, state.ReleaseWinForLock());
        Assert.Empty(state.Apply(Up("MetaLeft")).Strokes);
        Assert.Empty(state.ReleaseWinForLock());
    }

    [Theory]
    [InlineData("ControlLeft", "ShiftLeft")]
    [InlineData("ControlRight", "ShiftRight")]
    [InlineData("ShiftLeft", "ControlRight")]
    public void Ctrl_shift_esc_opens_task_manager_without_injecting_esc(string first, string second)
    {
        var state = new KeyboardState();
        state.Apply(Down(first));
        state.Apply(Down(second));

        KeyboardPlan plan = state.Apply(Down("Escape"));
        Assert.Equal(KeyboardAction.OpenTaskManager, plan.Action);
        Assert.Empty(plan.Strokes);

        // Esc's up is dropped; Ctrl and Shift are still held and released normally.
        Assert.Empty(state.Apply(Up("Escape")).Strokes);
        Assert.Equal(new[] { U(first) }, state.Apply(Up(first)).Strokes);
        Assert.Equal(new[] { K(second) }, state.Held);
    }

    [Fact]
    public void Esc_with_only_ctrl_is_injected()
    {
        var state = new KeyboardState();
        state.Apply(Down("ControlLeft"));
        KeyboardPlan plan = state.Apply(Down("Escape"));
        Assert.Equal(KeyboardAction.None, plan.Action);
        Assert.Equal(new[] { D("Escape") }, plan.Strokes);
    }

    [Fact]
    public void Release_all_forgets_swallowed_keys()
    {
        var state = new KeyboardState();
        state.Apply(Down("MetaLeft"));
        state.Apply(Down("KeyL"));
        state.ReleaseAll();

        // After a reset, L is an ordinary key again.
        Assert.Equal(new[] { D("KeyL") }, state.Apply(Down("KeyL")).Strokes);
    }

    [Fact]
    public void Pause_is_tracked_like_any_other_key()
    {
        var state = new KeyboardState();
        Assert.Equal(new[] { D("Pause") }, state.Apply(Down("Pause")).Strokes);
        Assert.Equal(new[] { U("Pause") }, state.ReleaseAll());
    }
}
