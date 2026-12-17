using CoaXis.Protocol.Viewer;
using CoaXis.Ui;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CoaXis.IpcTester;

/// <summary>
/// ModelEntityの連続移動とModelPropertyのParticle変更を送信する動作検証ページ。
/// </summary>
public sealed partial class MainForm
{
    private const string KeepOption = "(変更なし)";
    private const string DisableTextureOption = "(無効化)";
    private const string DefaultColorOption = "default";

    private CoaXisPanel _motionPage;
    private CoaXisTextBox _motionEntityId;
    private CoaXisComboBox _motionPattern;
    private CoaXisTextBox _motionCenterX;
    private CoaXisTextBox _motionCenterY;
    private CoaXisTextBox _motionCenterZ;
    private CoaXisTextBox _motionAmplitude;
    private CoaXisTextBox _motionPeriod;
    private CoaXisTextBox _motionInterval;
    private CoaXisButton _motionToggleButton;
    private CoaXisLabel _motionStatus;
    private CoaXisTextBox _particlePropertyId;
    private CoaXisComboBox _particleEmitter;
    private CoaXisComboBox _particleBehavior;
    private CoaXisComboBox _particleTexture;
    private CoaXisTextBox _particleColor;
    private CoaXisButton _particleSendButton;
    private CancellationTokenSource _motionCancellation;

    private void InitializeMotionPage()
    {
        _motionEntityId = new CoaXisTextBox { Dock = DockStyle.Fill };
        _motionPattern = CreateCombo("円運動 (XY平面)", "円運動 (XZ平面)", "往復 (X軸)", "往復 (Y軸)", "往復 (Z軸)");
        _motionCenterX = CreateNumberBox("0");
        _motionCenterY = CreateNumberBox("0");
        _motionCenterZ = CreateNumberBox("0");
        _motionAmplitude = CreateNumberBox("500");
        _motionPeriod = CreateNumberBox("4");
        _motionInterval = CreateNumberBox("33");
        _motionToggleButton = new CoaXisButton
        {
            AutoSize = true,
            Text = "移動開始",
            Variant = CoaXisButtonVariant.Primary
        };
        _motionStatus = new CoaXisLabel { AutoSize = true, Text = "停止中" };

        _particlePropertyId = new CoaXisTextBox { Dock = DockStyle.Fill };
        _particleEmitter = CreateCombo(KeepOption, nameof(ModelParticleEmitterType.None), nameof(ModelParticleEmitterType.Point),
            nameof(ModelParticleEmitterType.Box), nameof(ModelParticleEmitterType.Sphere), nameof(ModelParticleEmitterType.Surface));
        _particleBehavior = CreateCombo(KeepOption, nameof(ModelParticleBehaviorType.None), nameof(ModelParticleBehaviorType.Disperse),
            nameof(ModelParticleBehaviorType.Sparkle), nameof(ModelParticleBehaviorType.Emerge));
        _particleTexture = CreateCombo(KeepOption, DisableTextureOption, ModelParticleTextureId.Star, ModelParticleTextureId.Kira);
        _particleColor = new CoaXisTextBox { Dock = DockStyle.Fill };
        _particleSendButton = new CoaXisButton
        {
            AutoSize = true,
            Text = "Particle変更を送信",
            Variant = CoaXisButtonVariant.Primary
        };

        var layout = new CoaXisTableLayoutPanel
        {
            ColumnCount = 4,
            Dock = DockStyle.Top,
            AutoSize = true,
            SurfaceRole = CoaXisSurfaceRole.Background
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));

        AddSection(layout, "ModelEntity 連続移動（位置: CATIA座標系 mm）");
        AddRow(layout, "Entity ID", _motionEntityId, "パターン", _motionPattern);
        AddRow(layout, "中心 X", _motionCenterX, "中心 Y", _motionCenterY);
        AddRow(layout, "中心 Z", _motionCenterZ, "振幅/半径 (mm)", _motionAmplitude);
        AddRow(layout, "周期 (秒)", _motionPeriod, "送信間隔 (ms)", _motionInterval);
        AddRow(layout, string.Empty, _motionToggleButton, "状態", _motionStatus);

        AddSection(layout, "ModelProperty Particle変更");
        AddRow(layout, "Property ID", _particlePropertyId, "発生源", _particleEmitter);
        AddRow(layout, "挙動", _particleBehavior, "テクスチャ", _particleTexture);
        AddRow(layout, "色 (#RRGGBB)", _particleColor, "色の指定", new CoaXisLabel
        {
            AutoSize = true,
            Text = $"空欄=変更なし / {DefaultColorOption}=既定色へ戻す"
        });
        AddRow(layout, string.Empty, _particleSendButton, string.Empty, null);

        _motionPage = new CoaXisPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(20),
            SurfaceRole = CoaXisSurfaceRole.Background
        };
        _motionPage.Controls.Add(layout);

        _motionToggleButton.Click += async (_, _) => await ToggleMotionAsync();
        _particleSendButton.Click += async (_, _) => await SendParticleAsync();
        _navigationRail.AddPage("動作検証", CoaXisUiAssets.DevelopmentTwoIconResourceName, _motionPage);
    }

    private static CoaXisComboBox CreateCombo(params string[] items)
    {
        var combo = new CoaXisComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        combo.Items.AddRange(items);
        combo.SelectedIndex = 0;
        return combo;
    }

    private static CoaXisTextBox CreateNumberBox(string text)
    {
        return new CoaXisTextBox { Dock = DockStyle.Fill, Text = text };
    }

    private static void AddSection(TableLayoutPanel layout, string title)
    {
        var label = new CoaXisLabel { AutoSize = true, Role = CoaXisLabelRole.Brand, Text = title, Margin = new Padding(3, 16, 3, 6) };
        layout.RowCount++;
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(label, 0, layout.RowCount - 1);
        layout.SetColumnSpan(label, 4);
    }

    private static void AddRow(TableLayoutPanel layout, string leftLabel, Control left, string rightLabel, Control right)
    {
        layout.RowCount++;
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        int row = layout.RowCount - 1;
        layout.Controls.Add(new CoaXisLabel { AutoSize = true, Text = leftLabel, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 8, 6) }, 0, row);
        layout.Controls.Add(left, 1, row);
        layout.Controls.Add(new CoaXisLabel { AutoSize = true, Text = rightLabel, Anchor = AnchorStyles.Left, Margin = new Padding(16, 6, 8, 6) }, 2, row);
        if (right != null)
        {
            layout.Controls.Add(right, 3, row);
        }
    }

    private async Task ToggleMotionAsync()
    {
        if (_motionCancellation != null)
        {
            _motionCancellation.Cancel();
            return;
        }

        MotionSettings settings;
        try
        {
            settings = ReadMotionSettings();
        }
        catch (Exception exception)
        {
            _motionStatus.Text = $"入力エラー: {exception.Message}";
            return;
        }

        _motionCancellation = new CancellationTokenSource();
        _motionToggleButton.Text = "移動停止";
        _motionStatus.Text = "移動中";
        string finalStatus = "停止中";
        try
        {
            await RunMotionAsync(settings, _motionCancellation.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            finalStatus = $"停止: {exception.Message}";
            if (!IsDisposed)
            {
                AddExchange(IpcEventType.ToViewer.ModifyModelSet, "失敗", string.Empty, string.Empty, exception.Message);
            }
        }
        finally
        {
            _motionCancellation.Dispose();
            _motionCancellation = null;
            if (!IsDisposed)
            {
                _motionToggleButton.Text = "移動開始";
                _motionStatus.Text = finalStatus;
            }
        }
    }

    private MotionSettings ReadMotionSettings()
    {
        if (!Guid.TryParse(_motionEntityId.Text.Trim(), out Guid entityId))
        {
            throw new FormatException("Entity IDがGUID形式ではありません。");
        }

        float period = ParseFloat(_motionPeriod.Text, "周期");
        float interval = ParseFloat(_motionInterval.Text, "送信間隔");
        if (period <= 0 || interval < 1)
        {
            throw new FormatException("周期は0より大きく、送信間隔は1ms以上にしてください。");
        }

        return new MotionSettings(
            entityId,
            _motionPattern.SelectedIndex,
            new[]
            {
                ParseFloat(_motionCenterX.Text, "中心X"),
                ParseFloat(_motionCenterY.Text, "中心Y"),
                ParseFloat(_motionCenterZ.Text, "中心Z")
            },
            ParseFloat(_motionAmplitude.Text, "振幅"),
            period,
            (int)interval);
    }

    private static float ParseFloat(string text, string name)
    {
        if (!float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ||
            !float.IsFinite(value))
        {
            throw new FormatException($"{name}が数値ではありません。");
        }

        return value;
    }

    private async Task RunMotionAsync(MotionSettings settings, CancellationToken cancellationToken)
    {
        if (_client == null)
        {
            await ConnectAsync();
        }

        var stopwatch = Stopwatch.StartNew();
        int sent = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            double phase = 2 * Math.PI * stopwatch.Elapsed.TotalSeconds / settings.PeriodSeconds;
            float[] position = settings.Center.AsSpan().ToArray();
            float cos = (float)Math.Cos(phase) * settings.Amplitude;
            float sin = (float)Math.Sin(phase) * settings.Amplitude;
            switch (settings.Pattern)
            {
                case 0: position[0] += cos; position[1] += sin; break;
                case 1: position[0] += cos; position[2] += sin; break;
                case 2: position[0] += sin; break;
                case 3: position[1] += sin; break;
                default: position[2] += sin; break;
            }

            var payload = new ModelSetModificationPayload
            {
                Entities = new List<ModelEntityModificationDto>
                {
                    new() { Id = settings.EntityId, Position = position }
                }
            };
            IpcEnvelope request = IpcEnvelopeBuilder.Create(IpcEventType.ToViewer.ModifyModelSet, "CoaXisIpcTester", payload);
            string responseJson = await _client.SendAsync(request);
            (string result, string message) = ReadResult(responseJson);
            if (result != "成功")
            {
                throw new InvalidOperationException(message);
            }

            sent++;
            _motionStatus.Text = $"移動中: {sent}回送信 ({position[0]:F0}, {position[1]:F0}, {position[2]:F0})";
            await Task.Delay(settings.IntervalMilliseconds, cancellationToken);
        }
    }

    private async Task SendParticleAsync()
    {
        if (!Guid.TryParse(_particlePropertyId.Text.Trim(), out Guid propertyId))
        {
            CoaXisMessageBox.Show(this, "Property IDがGUID形式ではありません。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string color = _particleColor.Text.Trim();
        await ExecuteRequestAsync(
            IpcEventType.ToViewer.ModifyModelSet,
            "Particle変更を送信中",
            () => new ModelSetModificationPayload
            {
                Properties = new List<ModelPropertyModificationDto>
                {
                    new()
                    {
                        Id = propertyId,
                        ParticleEmitterType = SelectedOrNull(_particleEmitter),
                        ParticleBehaviorType = SelectedOrNull(_particleBehavior),
                        ParticleTextureId = _particleTexture.SelectedItem?.ToString() switch
                        {
                            KeepOption => null,
                            DisableTextureOption => string.Empty,
                            string id => id,
                            _ => null
                        },
                        ParticleColor = color.Length == 0
                            ? null
                            : string.Equals(color, DefaultColorOption, StringComparison.OrdinalIgnoreCase) ? string.Empty : color
                    }
                }
            });
    }

    private static string SelectedOrNull(CoaXisComboBox combo)
    {
        string value = combo.SelectedItem?.ToString();
        return value == KeepOption ? null : value;
    }

    // 選択通知のIDを検証用入力へ自動反映する。
    private void FillTargetIdFromNotification(IpcEnvelope notification)
    {
        if (notification.Payload.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        (string arrayName, CoaXisTextBox target) = notification.EventType switch
        {
            IpcEventType.FromViewer.ModelEntitySelected => ("entityIds", _motionEntityId),
            IpcEventType.FromViewer.ModelPropertySelected => ("propertyIds", _particlePropertyId),
            _ => (null, null)
        };
        if (target != null &&
            notification.Payload.TryGetProperty(arrayName, out JsonElement ids) &&
            ids.ValueKind == JsonValueKind.Array &&
            ids.GetArrayLength() > 0 &&
            ids[0].ValueKind == JsonValueKind.String)
        {
            target.Text = ids[0].GetString();
        }
    }

    private sealed record MotionSettings(
        Guid EntityId, int Pattern, float[] Center, float Amplitude, float PeriodSeconds, int IntervalMilliseconds);
}
