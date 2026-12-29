import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const read = path => readFileSync(new URL('../src/VoltManager/' + path, import.meta.url), 'utf8');
const shell = read('Shell/MainWindow.xaml');
const schedule = read('Windows/SchedulePowerActionWindow.xaml');
const tag = (xml, name) => xml.match(new RegExp('<[^<>]*\\bx:Name="' + name + '"[^<>]*>'))?.[0] ?? '';

test('scheduler handles translated strings, error feedback and keyboard without fixed-width actions', () => {
    assert.match(schedule, /Text="\{Binding (?:Path=)?Title,[^"]*AncestorType=\{x:Type Window\}/);
    assert.match(schedule, /<ScrollViewer[^>]*VerticalScrollBarVisibility="Auto"/);
    assert.match(schedule, /<WrapPanel/);
    for (const [field, label] of [['HoursTextBox','HoursLabel'], ['MinutesTextBox','MinutesLabel']]) {
        assert.match(tag(schedule, field), new RegExp('AutomationProperties.LabeledBy="\\{Binding ElementName=' + label + '\\}"'));
    }
    assert.match(tag(schedule, 'ErrorLabel'), /TextWrapping="Wrap"/);
    assert.match(tag(schedule, 'ErrorLabel'), /AutomationProperties.LiveSetting="Polite"/);
    assert.doesNotMatch(tag(schedule, 'ErrorLabel'), /Foreground="#/);
    for (const name of ['CancelButton', 'ConfirmButton']) {
        assert.match(tag(schedule, name), new RegExp('Click="' + name + '_Click"'));
        assert.doesNotMatch(tag(schedule, name), /IsDefault="True"|IsCancel="True"/);
        assert.doesNotMatch(tag(schedule, name), /\sWidth="/);
    }
});

test('native shell keeps window controls and retry/status wiring without rigid status-card width', () => {
    assert.match(shell, /MinHeight="460" MinWidth="680"/);
    assert.doesNotMatch(shell, /WindowStyle="None"|AllowsTransparency="True"/);
    assert.match(tag(shell, 'DashboardRetryButton'), /Click="DashboardRetry_Click"/);
    assert.match(tag(shell, 'DashboardStatusMessage'), /TextWrapping="Wrap"/);
    assert.match(tag(shell, 'DashboardTrayWait'), /TextWrapping="Wrap"/);
    assert.doesNotMatch(shell, /<Border\s+Width="420"/);
});

test('the actual nested menu popup has themed surface, keyboard traversal and a native high-contrast fallback', () => {
    assert.match(shell, /TrayMenuStyles.xaml/);
    const tray = read('Shell/TrayMenuStyles.xaml');
    assert.match(tray, /x:Name="PART_Popup"[\s\S]*?IsOpen="\{Binding IsSubmenuOpen,[^"]*TemplatedParent/);
    assert.match(tray, /<Popup\b[\s\S]*?ThemeSurfaceBrush[\s\S]*?<ScrollViewer\b[\s\S]*?<ItemsPresenter\b[\s\S]*?<\/Popup>/);
    assert.match(tray, /RecognizesAccessKey="True"/);
    for (const property of ['IsChecked', 'IsHighlighted', 'IsEnabled', 'HighContrast']) assert.ok(tray.includes(property), property);
    assert.doesNotMatch(tray, /<EventSetter|Click="|Command="|KeyDown="/);
});
