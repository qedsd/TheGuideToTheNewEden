using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;

namespace TheGuideToTheNewEden.Core.Models.ChannelIntel
{
    /// <summary>
    /// 预警设置
    /// </summary>
    public class ChannelIntelSetting : ObservableObject
    {
        private string listener;
        /// <summary>
        /// 角色
        /// </summary>
        public string Listener
        {
            get => listener;
            set => SetProperty(ref listener, value);
        }

        private List<string> channelID = new List<string>();
        /// <summary>
        /// 监听的频道
        /// </summary>
        public List<string> ChannelIDs
        {
            get => channelID;
            set => SetProperty(ref channelID, value);
        }

        private int locationID;
        /// <summary>
        /// 位置星系id
        /// </summary>
        public int LocationID
        {
            get => locationID;
            set => SetProperty(ref locationID, value);
        }

        private bool autoUpdateLocaltion = true;
        /// <summary>
        /// 自动依据本地频道更新位置星系
        /// </summary>
        public bool AutoUpdateLocaltion
        {
            get => autoUpdateLocaltion;
            set => SetProperty(ref autoUpdateLocaltion, value);
        }

        private int intelJumps = 4;
        /// <summary>
        /// 预警跳数
        /// </summary>
        public int IntelJumps
        {
            get => intelJumps;
            set
            {
                if (SetProperty(ref intelJumps, value))
                {
                    OnPropertyChanged(nameof(IntelJumpsValue));
                }
            }
        }

        /// <summary>
        /// WPF-UI NumberBox 的 Value 是 double?，直接绑定 int 可能不写回；
        /// 这个代理保证编辑后立即同步到 <see cref="IntelJumps"/>。不进入 JSON。
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        public double? IntelJumpsValue
        {
            get => IntelJumps;
            set
            {
                if (!value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value))
                {
                    return;
                }

                var next = (int)Math.Clamp(Math.Round(value.Value), 0, 8);
                if (IntelJumps != next)
                {
                    IntelJumps = next;
                }

                OnPropertyChanged(nameof(IntelJumpsValue));
            }
        }

        private int overlapType;
        /// <summary>
        /// 预警窗口显示方式
        /// 0 一直显示 1 必要时
        /// </summary>
        public int OverlapType
        {
            get => overlapType; set => SetProperty(ref overlapType, value);
        }

        private bool overlapNotify = true;
        /// <summary>
        /// 弹窗通知
        /// </summary>
        public bool OverlapNotify
        {
            get => overlapNotify;
            set => SetProperty(ref overlapNotify, value);
        }

        private int overlapStyle;
        public int OverlapStyle { get => overlapStyle; set => SetProperty(ref overlapStyle, value); }

        // 阶段 307：星图名称标签宽度阈值上收到全局设置（IntelGlobalSetting.LabelWidthThreshold）
        private bool playSoundForOwnMessages;
        public bool PlaySoundForOwnMessages
        {
            get => playSoundForOwnMessages;
            set => SetProperty(ref playSoundForOwnMessages, value);
        }

        private bool makeSound = true;
        /// <summary>
        /// 预警声
        /// </summary>
        public bool MakeSound
        {
            get => makeSound; set => SetProperty(ref makeSound, value);
        }

        private string soundFilePath;
        /// <summary>
        /// 预警声文件
        /// </summary>
        public string SoundFilePath
        {
            get => soundFilePath; set => SetProperty(ref soundFilePath, value);
        }

        private ObservableCollection<ChannelIntelSoundSetting> sounds = new ObservableCollection<ChannelIntelSoundSetting>();
        public ObservableCollection<ChannelIntelSoundSetting> Sounds
        {
            get => sounds;
            set => SetProperty(ref sounds, value);
        }

        /// <summary>
        /// 确保每跳声音设置与 <see cref="IntelJumps"/> 对齐（0..IntelJumps，共 IntelJumps+1 项）。
        /// 旧配置 / 外部写入的配置可能没有 Sounds，或数量与跳数不一致；这时界面会显示空列表，
        /// 预警按 0 跳去索引还会越界。此方法保留已有条目（按顺序），补默认项并重新编号 Id。
        /// </summary>
        public void EnsureSounds()
        {
            if (Sounds is null)
            {
                Sounds = new ObservableCollection<ChannelIntelSoundSetting>();
            }

            var target = Math.Clamp(IntelJumps, 0, 8) + 1;
            while (Sounds.Count < target)
            {
                Sounds.Add(new ChannelIntelSoundSetting
                {
                    Id = Sounds.Count,
                    Volume = 100,
                });
            }

            while (Sounds.Count > target)
            {
                Sounds.RemoveAt(Sounds.Count - 1);
            }

            for (var i = 0; i < Sounds.Count; i++)
            {
                if (Sounds[i] is null)
                {
                    Sounds[i] = new ChannelIntelSoundSetting { Volume = 100 };
                }

                Sounds[i].Id = i;
            }
        }

        private bool systemNotify = true;
        /// <summary>
        /// 系统消息通知
        /// </summary>
        public bool SystemNotify
        {
            get => systemNotify; set => SetProperty(ref systemNotify, value);
        }

        private List<string> nameDbs = new List<string>();
        /// <summary>
        /// 星系名语言数据库
        /// </summary>
        public List<string> NameDbs
        {
            get => nameDbs; set => SetProperty(ref nameDbs, value);
        }

        private string ignoreWords = "status";
        /// <summary>
        /// 忽视关键词
        /// </summary>
        public string IgnoreWords
        {
            get => ignoreWords; set => SetProperty(ref ignoreWords, value);
        }

        private string clearWords = "clr,clear";
        /// <summary>
        /// 解除预警关键词
        /// </summary>
        public string ClearWords
        {
            get => clearWords; set => SetProperty(ref clearWords, value);
        }

        private bool autoClear;
        /// <summary>
        /// 自动清除预警
        /// </summary>
        public bool AutoClear
        {
            get => autoClear;
            set => SetProperty(ref autoClear, value);
        }

        private double autoClearMinute = 20;
        /// <summary>
        /// 自动清除预警
        /// </summary>
        public double AutoClearMinute
        {
            get => autoClearMinute;
            set => SetProperty(ref autoClearMinute, value);
        }

        /// <summary>
        /// 自动降低预警
        /// </summary>
        private bool autoDowngrade;
        public bool AutoDowngrade
        {
            get => autoDowngrade;
            set => SetProperty(ref autoDowngrade, value);
        }
        /// <summary>
        /// 自动降低预警时间
        /// </summary>
        private double autoDowngradeMinute = 10;
        public double AutoDowngradeMinute
        {
            get => autoDowngradeMinute;
            set => SetProperty(ref autoDowngradeMinute, value);
        }

        /// <summary>
        /// 预警窗口透明度
        /// 0-100
        /// </summary>
        private int overlapOpacity = 80;
        public int OverlapOpacity
        {
            get => overlapOpacity;
            set => SetProperty(ref overlapOpacity, value);
        }

        private int winX = -1;
        public int WinX
        {
            get => winX;
            set => SetProperty(ref winX, value);
        }

        private int winY = -1;
        public int WinY
        {
            get => winY;
            set => SetProperty(ref winY, value);
        }

        private int winW = 500;
        public int WinW
        {
            get => winW;
            set => SetProperty(ref winW, value);
        }

        private int winH = 500;
        public int WinH
        {
            get => winH;
            set => SetProperty(ref winH, value);
        }

        private bool subZKB = false;
        /// <summary>
        /// KB预警
        /// </summary>
        public bool SubZKB
        {
            get => subZKB;
            set => SetProperty(ref subZKB, value);
        }

        private int kbTime = 300;
        /// <summary>
        /// KB预警有效时间
        /// </summary>
        public int KBTime
        {
            get => kbTime;
            set => SetProperty(ref kbTime, value);
        }
    }
    public class ChannelIntelSoundSetting : ObservableObject
    {
        private int id;
        public int Id
        {
            get => id;
            set => SetProperty(ref id, value);
        }

        private string filePath;
        public string FilePath
        {
            get => filePath;
            set => SetProperty(ref filePath, value);
        }

        private int volume = 100;
        public int Volume
        {
            get => volume;
            set => SetProperty(ref volume, value);
        }

        private bool loop;
        public bool Loop
        {
            get => loop;
            set => SetProperty(ref loop, value);
        }
    }
}
