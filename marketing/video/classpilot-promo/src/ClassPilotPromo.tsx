import React from 'react';
import {
  AbsoluteFill,
  Img,
  interpolate,
  Sequence,
  spring,
  staticFile,
  useCurrentFrame,
  useVideoConfig,
} from 'remotion';
import {COLORS, FONT} from './theme';

const clamp = {
  extrapolateLeft: 'clamp' as const,
  extrapolateRight: 'clamp' as const,
};

const fadeIn = (frame: number, start: number, duration = 14) =>
  interpolate(frame, [start, start + duration], [0, 1], clamp);

const rise = (frame: number, start: number, distance = 22) =>
  interpolate(frame, [start, start + 18], [distance, 0], clamp);

const Scene: React.FC<{children: React.ReactNode; bg?: string}> = ({
  children,
  bg = 'transparent',
}) => (
  <AbsoluteFill
    style={{
      backgroundColor: bg,
      fontFamily: FONT,
      color: COLORS.text,
      overflow: 'hidden',
    }}
  >
    {children}
  </AbsoluteFill>
);

const Background: React.FC = () => (
  <div
    style={{
      position: 'absolute',
      inset: 0,
      background:
        'radial-gradient(circle at 78% 8%, rgba(47,107,255,.34), transparent 42%), radial-gradient(circle at 12% 92%, rgba(103,215,255,.12), transparent 40%), linear-gradient(135deg,#07182F 0%,#0F2E57 58%,#1D4C86 100%)',
    }}
  />
);

const Grid: React.FC<{opacity?: number}> = ({opacity = 0.06}) => (
  <div
    style={{
      position: 'absolute',
      inset: 0,
      opacity,
      backgroundImage:
        'linear-gradient(rgba(245,240,230,.55) 1px, transparent 1px), linear-gradient(90deg, rgba(245,240,230,.55) 1px, transparent 1px)',
      backgroundSize: '72px 72px',
      maskImage: 'radial-gradient(circle at 50% 50%, black, transparent 78%)',
    }}
  />
);

const Kicker: React.FC<{children: React.ReactNode; color?: string}> = ({
  children,
  color = COLORS.cyan,
}) => (
  <div
    style={{
      fontSize: 16,
      fontWeight: 700,
      letterSpacing: 6,
      color,
      marginBottom: 22,
    }}
  >
    {children}
  </div>
);

const Hook: React.FC = () => {
  const frame = useCurrentFrame();
  const opacity = fadeIn(frame, 4, 18);
  const line = interpolate(frame, [18, 44], [0, 1], clamp);

  return (
    <Scene>
      <Background />
      <Grid />
      <div
        style={{
          position: 'absolute',
          inset: 0,
          padding: '122px 150px',
          display: 'flex',
          flexDirection: 'column',
          justifyContent: 'center',
        }}
      >
        <div style={{opacity}}>
          <Kicker>CLASSROOM · WINDOWS</Kicker>
          <div
            style={{
              fontSize: 96,
              fontWeight: 800,
              lineHeight: 1.18,
              letterSpacing: -2,
            }}
          >
            教室电脑，
            <br />
            <span style={{color: COLORS.cyan}}>不该只用来放 PPT。</span>
          </div>
        </div>
        <div
          style={{
            width: 560 * line,
            height: 8,
            borderRadius: 8,
            background: `linear-gradient(90deg,${COLORS.blue},${COLORS.cyan})`,
            marginTop: 54,
          }}
        />
        <div
          style={{
            marginTop: 28,
            fontSize: 24,
            color: COLORS.muted,
            opacity: fadeIn(frame, 30, 18),
          }}
        >
          ClassPilot · 一个给教室电脑用的班级管理工具
        </div>
      </div>
    </Scene>
  );
};

const painCards = [
  {title: '课表', note: '贴在墙上', x: -470, y: -160, delay: 6},
  {title: '抽签', note: '随手点学号', x: 210, y: -80, delay: 18},
  {title: '计时', note: '手机闹钟', x: -330, y: 170, delay: 30},
  {title: '值日', note: '每天问一遍', x: 330, y: 190, delay: 42},
];

const Pain: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();

  return (
    <Scene>
      <Background />
      <Grid />
      <div style={{position: 'absolute', inset: 0}}>
        <div
          style={{
            position: 'absolute',
            left: 150,
            top: 118,
            fontSize: 17,
            letterSpacing: 5,
            color: COLORS.dim,
            opacity: fadeIn(frame, 0, 16),
          }}
        >
          DAILY CLASSROOM
        </div>
        <div
          style={{
            position: 'absolute',
            left: 150,
            top: 164,
            fontSize: 66,
            fontWeight: 800,
            letterSpacing: -1,
            opacity: fadeIn(frame, 0, 18),
          }}
        >
          它们散在不同地方。
        </div>

        {painCards.map((card, index) => {
          const p = spring({
            frame: frame - card.delay,
            fps,
            config: {damping: 18, stiffness: 80},
          });
          return (
            <div
              key={card.title}
              style={{
                position: 'absolute',
                left: `calc(50% + ${card.x}px)`,
                top: `calc(54% + ${card.y}px)`,
                width: 290,
                padding: '28px 30px',
                borderRadius: 22,
                background: 'rgba(13,35,66,.82)',
                border: '1px solid rgba(103,215,255,.2)',
                boxShadow: '0 20px 50px rgba(0,0,0,.2)',
                transform: `translateY(${(1 - p) * 34}px) scale(${0.94 + p * 0.06})`,
                opacity: p,
              }}
            >
              <div style={{fontSize: 13, color: COLORS.cyan, letterSpacing: 3}}>
                0{index + 1}
              </div>
              <div style={{fontSize: 34, fontWeight: 700, marginTop: 8}}>
                {card.title}
              </div>
              <div style={{fontSize: 18, color: COLORS.muted, marginTop: 6}}>
                {card.note}
              </div>
            </div>
          );
        })}

        <div
          style={{
            position: 'absolute',
            left: 150,
            bottom: 96,
            fontSize: 22,
            color: COLORS.muted,
            opacity: fadeIn(frame, 58, 20),
          }}
        >
          一堂课要用的东西，不该靠记忆和运气。
        </div>
      </div>
    </Scene>
  );
};

const Reveal: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const scale = spring({frame, fps, config: {damping: 16, stiffness: 70}});

  return (
    <Scene>
      <Background />
      <Grid opacity={0.04} />
      <div
        style={{
          position: 'absolute',
          inset: 0,
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'center',
          gap: 72,
        }}
      >
        <Img
          src={staticFile('assets/classpilot-icon.png')}
          style={{
            width: 300,
            height: 300,
            transform: `scale(${0.8 + scale * 0.2})`,
            filter: 'drop-shadow(0 28px 50px rgba(0,0,0,.35))',
          }}
        />
        <div style={{opacity: fadeIn(frame, 10, 18)}}>
          <div style={{fontSize: 18, letterSpacing: 7, color: COLORS.cyan}}>
            CLASSPILOT · 01
          </div>
          <div
            style={{
              fontSize: 108,
              fontWeight: 800,
              letterSpacing: -3,
              lineHeight: 1.05,
              marginTop: 16,
            }}
          >
            ClassPilot
          </div>
          <div
            style={{
              fontSize: 30,
              color: COLORS.muted,
              marginTop: 20,
              lineHeight: 1.5,
            }}
          >
            课表 · 铃声 · 抽签 · 计时 · 值日
            <br />
            一个界面，全部收好。
          </div>
        </div>
      </div>
    </Scene>
  );
};

const TimetableRow: React.FC<{
  index: number;
  time: string;
  subject: string;
  accent?: boolean;
}> = ({index, time, subject, accent}) => (
  <div
    style={{
      display: 'flex',
      alignItems: 'center',
      gap: 18,
      padding: '14px 18px',
      borderRadius: 14,
      background: accent ? 'rgba(47,107,255,.10)' : 'transparent',
      border: accent ? '1px solid rgba(47,107,255,.22)' : '1px solid transparent',
    }}
  >
    <div style={{fontSize: 14, color: '#8A94A6', width: 26}}>{index}</div>
    <div style={{fontSize: 16, color: '#5C6472', width: 78}}>{time}</div>
    <div style={{fontSize: 19, fontWeight: 600, color: '#1F2329'}}>{subject}</div>
  </div>
);

const DesktopDemo: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const enter = spring({frame, fps, config: {damping: 20, stiffness: 60}});
  const callout = (delay: number) => fadeIn(frame, delay, 16);

  return (
    <Scene>
      <Background />
      <Grid opacity={0.05} />
      <div
        style={{
          position: 'absolute',
          inset: 0,
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'center',
        }}
      >
        <div
          style={{
            width: 1440,
            height: 760,
            borderRadius: 30,
            background: '#F4F7FC',
            boxShadow: '0 40px 90px rgba(0,0,0,.35)',
            transform: `translateY(${(1 - enter) * 28}px) scale(${0.97 + enter * 0.03})`,
            opacity: enter,
            overflow: 'hidden',
            display: 'flex',
          }}
        >
          <div
            style={{
              width: 310,
              background: '#07182F',
              color: COLORS.text,
              padding: '30px 26px',
              display: 'flex',
              flexDirection: 'column',
            }}
          >
            <div style={{display: 'flex', alignItems: 'center', gap: 14}}>
              <Img
                src={staticFile('assets/classpilot-icon.png')}
                style={{width: 54, height: 54, borderRadius: 14}}
              />
              <div>
                <div style={{fontSize: 18, fontWeight: 700}}>ClassPilot</div>
                <div style={{fontSize: 11, color: COLORS.dim, letterSpacing: 2}}>
                  CLASSROOM
                </div>
              </div>
            </div>
            <div
              style={{
                marginTop: 36,
                padding: '16px 18px',
                borderRadius: 16,
                background: 'rgba(103,215,255,.1)',
                border: '1px solid rgba(103,215,255,.18)',
              }}
            >
              <div style={{fontSize: 12, color: COLORS.cyan}}>当前</div>
              <div style={{fontSize: 28, fontWeight: 700, marginTop: 6}}>数学</div>
              <div style={{fontSize: 13, color: COLORS.muted, marginTop: 4}}>
                距下课 12:36
              </div>
            </div>
            <div style={{marginTop: 24, fontSize: 13, color: COLORS.dim}}>
              下节 · 英语 08:55
            </div>
            <div style={{marginTop: 'auto', fontSize: 12, color: COLORS.dim}}>
              今日值日 · 第三组
            </div>
          </div>

          <div style={{flex: 1, padding: '34px 38px', color: '#1F2329'}}>
            <div
              style={{
                display: 'flex',
                alignItems: 'center',
                justifyContent: 'space-between',
              }}
            >
              <div style={{fontSize: 26, fontWeight: 700}}>今日课表</div>
              <div
                style={{
                  padding: '8px 14px',
                  borderRadius: 99,
                  background: '#E8F0FF',
                  color: '#2463D4',
                  fontSize: 13,
                  fontWeight: 600,
                }}
              >
                第 15 周 · 周四
              </div>
            </div>
            <div style={{marginTop: 22, display: 'grid', gap: 6}}>
              <TimetableRow index={1} time="08:00" subject="数学" accent />
              <TimetableRow index={2} time="08:55" subject="英语" />
              <TimetableRow index={3} time="10:25" subject="物理" />
              <TimetableRow index={4} time="11:20" subject="音乐" />
              <TimetableRow index={5} time="13:30" subject="生涯规划" />
              <TimetableRow index={6} time="14:30" subject="生物" />
            </div>
          </div>
        </div>

        {[
          {text: '课表常驻，不挡 PPT', x: 40, y: 90, delay: 24},
          {text: '上下课自动提醒', x: 1500, y: 90, delay: 38},
          {text: '随机抽签，抽过不重复', x: 1450, y: 960, delay: 52},
          {text: '倒计时 / 正计时', x: 40, y: 960, delay: 66},
        ].map((item) => (
          <div
            key={item.text}
            style={{
              position: 'absolute',
              left: item.x,
              top: item.y,
              padding: '12px 18px',
              borderRadius: 99,
              background: 'rgba(7,24,47,.9)',
              border: '1px solid rgba(103,215,255,.3)',
              color: COLORS.text,
              fontSize: 18,
              fontWeight: 600,
              opacity: callout(item.delay),
              transform: `translateY(${(1 - callout(item.delay)) * 10}px)`,
            }}
          >
            {item.text}
          </div>
        ))}
      </div>
    </Scene>
  );
};

const PhoneDemo: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const enter = spring({frame, fps, config: {damping: 18, stiffness: 70}});

  return (
    <Scene>
      <Background />
      <Grid opacity={0.04} />
      <div
        style={{
          position: 'absolute',
          inset: 0,
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'center',
          gap: 150,
        }}
      >
        <div style={{width: 640}}>
          <Kicker>PHONE REMOTE</Kicker>
          <div
            style={{
              fontSize: 74,
              fontWeight: 800,
              lineHeight: 1.2,
              letterSpacing: -1.5,
            }}
          >
            老师不用装 App，
            <br />
            <span style={{color: COLORS.cyan}}>手机就能管教室。</span>
          </div>
          <div
            style={{
              marginTop: 30,
              fontSize: 22,
              lineHeight: 1.7,
              color: COLORS.muted,
              opacity: fadeIn(frame, 26, 18),
            }}
          >
            扫码或输入配对码，查看课表、抽签、
            <br />
            调倒计时，发一条“传旨”到教室屏幕。
          </div>
          <div
            style={{
              marginTop: 28,
              display: 'flex',
              gap: 10,
              opacity: fadeIn(frame, 44, 18),
            }}
          >
            {['只读', '同学', '班主任/授权'].map((role, i) => (
              <div
                key={role}
                style={{
                  padding: '9px 16px',
                  borderRadius: 99,
                  fontSize: 15,
                  color: i === 2 ? COLORS.text : COLORS.muted,
                  background:
                    i === 2 ? 'rgba(47,107,255,.85)' : 'rgba(255,255,255,.06)',
                  border: '1px solid rgba(255,255,255,.1)',
                }}
              >
                {role}
              </div>
            ))}
          </div>
        </div>

        <div
          style={{
            width: 420,
            height: 850,
            borderRadius: 54,
            background: '#07182F',
            border: '10px solid #16233A',
            boxShadow: '0 40px 90px rgba(0,0,0,.4)',
            transform: `translateY(${(1 - enter) * 40}px) rotate(${(1 - enter) * 5}deg)`,
            opacity: enter,
            overflow: 'hidden',
          }}
        >
          <div
            style={{
              height: 120,
              padding: '30px 26px 18px',
              background: 'linear-gradient(135deg,#2F6BFF,#67D7FF)',
              color: '#fff',
            }}
          >
            <div style={{fontSize: 22, fontWeight: 700}}>ClassPilot</div>
            <div style={{fontSize: 12, opacity: 0.85, marginTop: 4}}>
              手机遥控 · 班机已连接
            </div>
          </div>
          <div style={{padding: 20}}>
            <div
              style={{
                borderRadius: 18,
                background: '#fff',
                color: '#1F2329',
                padding: 20,
              }}
            >
              <div style={{fontSize: 12, color: '#8A94A6'}}>传旨 · 班主任</div>
              <div style={{fontSize: 21, fontWeight: 700, marginTop: 10, lineHeight: 1.4}}>
                今天下午第三节
                <br />
                改成自习。
              </div>
              <div style={{fontSize: 13, color: '#5C6472', marginTop: 10}}>
                —— 班主任 · 致：全班
              </div>
              <div
                style={{
                  marginTop: 16,
                  height: 38,
                  borderRadius: 10,
                  background: '#2F6BFF',
                  color: '#fff',
                  display: 'flex',
                  alignItems: 'center',
                  justifyContent: 'center',
                  fontSize: 14,
                  fontWeight: 600,
                }}
              >
                发送到教室屏幕
              </div>
            </div>
            <div
              style={{
                marginTop: 16,
                borderRadius: 16,
                background: 'rgba(255,255,255,.06)',
                padding: 16,
                color: COLORS.muted,
                fontSize: 13,
                lineHeight: 1.6,
              }}
            >
              普通同学只能查看；
              <br />
              改课、传旨需要班主任或授权码。
            </div>
          </div>
        </div>
      </div>
    </Scene>
  );
};

const Trust: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const items = [
    {title: '本地数据', text: '不采集学生信息\n不上传花名册'},
    {title: '免费开源', text: '没有付费墙\n代码在 GitHub'},
    {title: '自动更新', text: '发现新版本\n可选 / 不强制'},
  ];

  return (
    <Scene>
      <Background />
      <Grid opacity={0.04} />
      <div
        style={{
          position: 'absolute',
          inset: 0,
          padding: '130px 150px',
          display: 'flex',
          flexDirection: 'column',
          justifyContent: 'center',
        }}
      >
        <Kicker>WHY CLASSPILOT</Kicker>
        <div style={{fontSize: 64, fontWeight: 800, letterSpacing: -1}}>
          它是一个工具，
          <br />
          不是一个监控软件。
        </div>
        <div
          style={{
            marginTop: 56,
            display: 'grid',
            gridTemplateColumns: 'repeat(3, 1fr)',
            gap: 24,
          }}
        >
          {items.map((item, index) => {
            const p = spring({
              frame: frame - 28 - index * 10,
              fps,
              config: {damping: 18, stiffness: 80},
            });
            return (
              <div
                key={item.title}
                style={{
                  padding: '30px 30px 28px',
                  borderRadius: 22,
                  background: 'rgba(13,35,66,.8)',
                  border: '1px solid rgba(103,215,255,.18)',
                  opacity: p,
                  transform: `translateY(${(1 - p) * 24}px)`,
                }}
              >
                <div style={{fontSize: 14, color: COLORS.cyan, letterSpacing: 4}}>
                  0{index + 1}
                </div>
                <div style={{fontSize: 30, fontWeight: 700, marginTop: 10}}>
                  {item.title}
                </div>
                <div
                  style={{
                    fontSize: 18,
                    color: COLORS.muted,
                    marginTop: 10,
                    whiteSpace: 'pre-line',
                    lineHeight: 1.65,
                  }}
                >
                  {item.text}
                </div>
              </div>
            );
          })}
        </div>
      </div>
    </Scene>
  );
};

const Outro: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const p = spring({frame, fps, config: {damping: 18, stiffness: 70}});

  return (
    <Scene>
      <Background />
      <Grid opacity={0.04} />
      <div
        style={{
          position: 'absolute',
          inset: 0,
          display: 'flex',
          flexDirection: 'column',
          alignItems: 'center',
          justifyContent: 'center',
          transform: `scale(${0.96 + p * 0.04})`,
          opacity: p,
        }}
      >
        <Img
          src={staticFile('assets/classpilot-icon.png')}
          style={{width: 210, height: 210, borderRadius: 48}}
        />
        <div
          style={{
            fontSize: 92,
            fontWeight: 800,
            letterSpacing: -2,
            marginTop: 28,
          }}
        >
          ClassPilot
        </div>
        <div style={{fontSize: 28, color: COLORS.muted, marginTop: 12}}>
          让班级事务井井有条。
        </div>
        <div
          style={{
            marginTop: 42,
            display: 'flex',
            gap: 18,
            fontSize: 18,
            color: COLORS.text,
          }}
        >
          <span style={{padding: '10px 18px', borderRadius: 99, background: 'rgba(255,255,255,.08)'}}>
            GitHub · winter-QB/banji
          </span>
          <span style={{padding: '10px 18px', borderRadius: 99, background: 'rgba(47,107,255,.85)'}}>
            公众号回复 ClassPilot
          </span>
        </div>
      </div>
    </Scene>
  );
};

export const ClassPilotPromo: React.FC = () => {
  return (
    <AbsoluteFill style={{backgroundColor: COLORS.bg}}>
      <Sequence from={0} durationInFrames={75}>
        <Hook />
      </Sequence>
      <Sequence from={75} durationInFrames={120}>
        <Pain />
      </Sequence>
      <Sequence from={195} durationInFrames={135}>
        <Reveal />
      </Sequence>
      <Sequence from={330} durationInFrames={240}>
        <DesktopDemo />
      </Sequence>
      <Sequence from={570} durationInFrames={180}>
        <PhoneDemo />
      </Sequence>
      <Sequence from={750} durationInFrames={180}>
        <Trust />
      </Sequence>
      <Sequence from={930} durationInFrames={150}>
        <Outro />
      </Sequence>
    </AbsoluteFill>
  );
};
