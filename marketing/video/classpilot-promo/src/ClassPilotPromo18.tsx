import React from 'react';
import {
  AbsoluteFill,
  Audio,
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

const fade = (frame: number, start = 0, duration = 10) =>
  interpolate(frame, [start, start + duration], [0, 1], clamp);
const rise = (frame: number, start = 0, distance = 16) =>
  interpolate(frame, [start, start + 12], [distance, 0], clamp);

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

const Gradient: React.FC = () => (
  <div
    style={{
      position: 'absolute',
      inset: 0,
      background:
        'radial-gradient(circle at 82% 8%, rgba(47,107,255,.35), transparent 42%), radial-gradient(circle at 10% 95%, rgba(103,215,255,.13), transparent 38%), linear-gradient(135deg,#07182F 0%,#0F2E57 58%,#1D4C86 100%)',
    }}
  />
);

const Grid: React.FC<{opacity?: number}> = ({opacity = 0.05}) => (
  <div
    style={{
      position: 'absolute',
      inset: 0,
      opacity,
      backgroundImage:
        'linear-gradient(rgba(245,240,230,.5) 1px, transparent 1px), linear-gradient(90deg, rgba(245,240,230,.5) 1px, transparent 1px)',
      backgroundSize: '72px 72px',
      maskImage: 'radial-gradient(circle at 50% 50%, black, transparent 80%)',
    }}
  />
);

const Kicker: React.FC<{children: React.ReactNode}> = ({children}) => (
  <div style={{fontSize: 15, letterSpacing: 5, color: COLORS.cyan, fontWeight: 700}}>
    {children}
  </div>
);

const Heading: React.FC<{
  kicker: string;
  title: React.ReactNode;
  sub?: string;
  frame: number;
  align?: 'left' | 'center';
}> = ({kicker, title, sub, frame, align = 'left'}) => (
  <div
    style={{
      textAlign: align,
      opacity: fade(frame, 2, 10),
      transform: `translateY(${rise(frame, 2)}px)`,
    }}
  >
    <Kicker>{kicker}</Kicker>
    <div
      style={{
        fontSize: 72,
        fontWeight: 800,
        lineHeight: 1.16,
        letterSpacing: -1.5,
        marginTop: 16,
      }}
    >
      {title}
    </div>
    {sub ? (
      <div
        style={{
          fontSize: 23,
          color: COLORS.muted,
          lineHeight: 1.55,
          marginTop: 20,
        }}
      >
        {sub}
      </div>
    ) : null}
  </div>
);

const Hook: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const grow = spring({
    frame: frame - 4,
    fps,
    config: {damping: 26, stiffness: 40, mass: 1},
  });
  // Windows 加载条那种透明光块，贯穿整个横屏
  const sweepX = interpolate(frame, [6, 112], [-0.34, 1], clamp);
  const sweepOpacity = interpolate(frame, [0, 8, 96, 118], [0, 1, 1, 0], clamp);

  return (
    <Scene>
      <Gradient />
      <Grid />
      <div
        style={{
          position: 'absolute',
          inset: 0,
          display: 'flex',
          flexDirection: 'column',
          alignItems: 'center',
          justifyContent: 'center',
          textAlign: 'center',
        }}
      >
        <Kicker>CLASSROOM · WINDOWS</Kicker>
        <div
          style={{
            fontSize: 104,
            fontWeight: 800,
            lineHeight: 1.14,
            letterSpacing: -2,
            marginTop: 24,
            opacity: fade(frame),
            transform: `translateY(${rise(frame)}px)`,
          }}
        >
          教室电脑，
          <br />
          <span style={{color: COLORS.cyan}}>不止可以用来放 PPT。</span>
        </div>
        <div
          style={{
            position: 'absolute',
            left: 0,
            right: 0,
            bottom: 128,
            height: 10,
            background: 'rgba(255,255,255,.08)',
          }}
        >
          <div
            style={{
              position: 'absolute',
              left: '50%',
              top: 0,
              width: `calc(100% * ${grow})`,
              height: '100%',
              transform: 'translateX(-50%)',
              borderRadius: 6,
              background: `linear-gradient(90deg,${COLORS.blue},${COLORS.cyan})`,
              boxShadow: '0 0 26px rgba(103,215,255,.45)',
            }}
          >
            <div
              style={{
                position: 'absolute',
                top: 0,
                bottom: 0,
                left: `${sweepX * 100}%`,
                width: '34%',
                background:
                  'linear-gradient(90deg, rgba(255,255,255,0), rgba(255,255,255,.9), rgba(255,255,255,0))',
                opacity: sweepOpacity,
              }}
            />
          </div>
        </div>
      </div>
    </Scene>
  );
};

const Question: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const q1 = spring({frame: frame - 0, fps, config: {damping: 18, stiffness: 150}});
  const q2 = spring({frame: frame - 8, fps, config: {damping: 18, stiffness: 145}});
  const mark = spring({frame: frame - 2, fps, config: {damping: 22, stiffness: 80}});

  return (
    <Scene>
      <Gradient />
      <Grid opacity={0.035} />
      <div
        style={{
          position: 'absolute',
          inset: 0,
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'center',
          opacity: 0.07,
          transform: `scale(${0.8 + mark * 0.25})`,
        }}
      >
        <div style={{fontSize: 640, fontWeight: 800, color: COLORS.cyan, lineHeight: 1}}>？</div>
      </div>
      <div
        style={{
          position: 'absolute',
          inset: 0,
          display: 'flex',
          flexDirection: 'column',
          alignItems: 'center',
          justifyContent: 'center',
          textAlign: 'center',
        }}
      >
        <div
          style={{
            fontSize: 36,
            color: COLORS.muted,
            letterSpacing: 4,
            opacity: q1,
            transform: `translateY(${(1 - q1) * 18}px)`,
          }}
        >
          你可能会问
        </div>
        <div
          style={{
            fontSize: 82,
            fontWeight: 800,
            letterSpacing: -1,
            marginTop: 18,
            opacity: q2,
            transform: `translateY(${(1 - q2) * 20}px)`,
          }}
        >
          那还能用来干什么？
        </div>
      </div>
    </Scene>
  );
};

type ProblemKind = 'timetable' | 'pick' | 'timer' | 'message';

const ProblemMotif: React.FC<{kind: ProblemKind}> = ({kind}) => {
  if (kind === 'timetable') {
    return (
      <div
        style={{
          width: 560,
          padding: 30,
          borderRadius: 24,
          background: '#F7F9FD',
          color: '#1F2329',
          boxShadow: '0 30px 70px rgba(0,0,0,.3)',
        }}
      >
        <div style={{fontSize: 14, color: '#8A94A6'}}>今日课表 · 周五</div>
        <div style={{display: 'flex', alignItems: 'center', gap: 18, marginTop: 18}}>
          <div style={{fontSize: 46, fontWeight: 800}}>第 3 节</div>
          <div style={{fontSize: 28, color: '#8A94A6', textDecoration: 'line-through'}}>物理</div>
          <div style={{fontSize: 32, color: '#2F6BFF'}}>→</div>
          <div style={{fontSize: 42, fontWeight: 800, color: '#2463D4'}}>自习</div>
        </div>
        <div style={{marginTop: 22, padding: '12px 14px', borderRadius: 12, background: '#E8F0FF', color: '#2463D4', fontSize: 15}}>
          桌面课表已同步
        </div>
        <div style={{marginTop: 14, padding: '12px 14px', borderRadius: 12, background: '#FFF1F1', color: '#D92D20', fontSize: 15}}>
          黑板上的“物理”还没擦
        </div>
      </div>
    );
  }
  if (kind === 'pick') {
    return (
      <div style={{width: 560, padding: 30, borderRadius: 24, background: 'rgba(13,35,66,.9)', border: '1px solid rgba(103,215,255,.2)'}}>
        <div style={{fontSize: 14, color: COLORS.cyan, letterSpacing: 3}}>随机抽签</div>
        <div style={{display: 'flex', gap: 16, marginTop: 24}}>
          {['07', '12', '23'].map((n, i) => (
            <div
              key={n}
              style={{
                width: 112,
                height: 112,
                borderRadius: 99,
                display: 'flex',
                alignItems: 'center',
                justifyContent: 'center',
                fontSize: 38,
                fontWeight: 800,
                background: i === 0 ? '#2F6BFF' : 'rgba(255,255,255,.07)',
                border: i === 0 ? '2px solid #67D7FF' : '1px solid rgba(255,255,255,.12)',
              }}
            >
              {n}
            </div>
          ))}
        </div>
        <div style={{marginTop: 24, fontSize: 18, color: '#FFB4AB'}}>又抽到 07？同学：怎么老是我</div>
      </div>
    );
  }
  if (kind === 'timer') {
    return (
      <div style={{width: 560, padding: 28, borderRadius: 24, background: 'rgba(13,35,66,.9)', border: '1px solid rgba(103,215,255,.2)', textAlign: 'center'}}>
        <div
          style={{
            width: 300,
            height: 300,
            margin: '0 auto',
            borderRadius: '50%',
            background: 'conic-gradient(#2F6BFF 0deg 280deg, rgba(255,255,255,.08) 280deg)',
            display: 'flex',
            alignItems: 'center',
            justifyContent: 'center',
          }}
        >
          <div style={{width: 244, height: 244, borderRadius: '50%', background: '#0A1A30', display: 'flex', alignItems: 'center', justifyContent: 'center', fontSize: 50, fontWeight: 800}}>
            05:00
          </div>
        </div>
        <div style={{marginTop: 20, color: '#FFB4AB', fontSize: 18}}>时间到了，老师在找手机</div>
      </div>
    );
  }
  return (
    <div style={{width: 560, padding: 28, borderRadius: 24, background: 'rgba(13,35,66,.9)', border: '1px solid rgba(103,215,255,.2)'}}>
      <div style={{fontSize: 14, color: COLORS.cyan, letterSpacing: 3}}>传话</div>
      <div style={{marginTop: 20, padding: '18px 20px', borderRadius: '18px 18px 18px 4px', background: '#FFFFFF', color: '#1F2329', fontSize: 19, lineHeight: 1.5}}>
        老师：把作业收一下，
        <br />
        下午第一节课前送到办公室。
      </div>
      <div style={{marginTop: 26, padding: '16px 18px', borderRadius: 14, background: 'rgba(255,255,255,.06)', color: COLORS.muted, fontSize: 17}}>
        同学跑到办公室，老师已经去上课了。
      </div>
    </div>
  );
};

const ProblemBeat: React.FC<{
  kind: ProblemKind;
  no: string;
  title: React.ReactNode;
  note: string;
  flip?: boolean;
}> = ({kind, no, title, note, flip}) => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const text = spring({frame: frame - 0, fps, config: {damping: 18, stiffness: 145}});
  const card = spring({frame: frame - 8, fps, config: {damping: 18, stiffness: 110}});
  return (
    <Scene>
      <Gradient />
      <Grid />
      <div
        style={{
          position: 'absolute',
          top: '50%',
          transform: 'translateY(-50%)',
          width: 760,
          left: flip ? 'auto' : 120,
          right: flip ? 120 : 'auto',
          opacity: text,
          transformOrigin: flip ? 'right center' : 'left center',
        }}
      >
        <Kicker>{no} · MORE QUESTIONS</Kicker>
        <div style={{fontSize: 58, fontWeight: 800, lineHeight: 1.2, letterSpacing: -1, marginTop: 14}}>
          {title}
        </div>
        <div style={{fontSize: 19, color: COLORS.muted, lineHeight: 1.65, marginTop: 18}}>
          {note}
        </div>
      </div>
      <div
        style={{
          position: 'absolute',
          top: 200,
          width: 600,
          left: flip ? 140 : 'auto',
          right: flip ? 'auto' : 140,
          opacity: card,
          transform: `translateY(${(1 - card) * 20}px)`,
        }}
      >
        <ProblemMotif kind={kind} />
      </div>
    </Scene>
  );
};


const Bridge: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const a = spring({frame: frame - 0, fps, config: {damping: 17, stiffness: 160}});
  const b = spring({frame: frame - 7, fps, config: {damping: 17, stiffness: 150}});
  return (
    <Scene>
      <Gradient />
      <Grid opacity={0.03} />
      <div
        style={{
          position: 'absolute',
          inset: 0,
          display: 'flex',
          flexDirection: 'column',
          alignItems: 'center',
          justifyContent: 'center',
          textAlign: 'center',
        }}
      >
        <div
          style={{
            fontSize: 38,
            color: COLORS.muted,
            letterSpacing: 3,
            opacity: a,
            transform: `translateY(${(1 - a) * 16}px)`,
          }}
        >
          有没有什么办法
        </div>
        <div
          style={{
            fontSize: 74,
            fontWeight: 800,
            letterSpacing: -1,
            marginTop: 20,
            opacity: b,
            transform: `translateY(${(1 - b) * 18}px)`,
          }}
        >
          可以把它们集成合一？
        </div>
      </div>
    </Scene>
  );
};
const pain = [
  {t: '课表', s: '贴在墙上', x: 520, y: 310, d: 0, r: -3},
  {t: '抽签', s: '随手点学号', x: 1200, y: 310, d: 5, r: 2},
  {t: '计时', s: '手机闹钟', x: 240, y: 600, d: 10, r: -2},
  {t: '值日', s: '每节课之前“谁擦黑板？”', x: 1440, y: 600, d: 15, r: 3},
  {t: '传话', s: '老师叫同学跑两回', x: 820, y: 790, d: 20, r: -1},
];

const Pain: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  return (
    <Scene>
      <Gradient />
      <Grid />
      <div style={{position: 'absolute', inset: 0}}>
        <div style={{position: 'absolute', left: 140, top: 110, right: 140}}>
          <Heading
            kicker="DAILY CLASSROOM"
            title="它们散在不同地方。"
            frame={frame}
          />
        </div>
        {pain.map((p, i) => {
          const s = spring({frame: frame - p.d, fps, config: {damping: 18, stiffness: 90}});
          return (
            <div
              key={p.t}
              style={{
                position: 'absolute',
                left: p.x,
                top: p.y,
                width: 320,
                padding: '28px 32px',
                borderRadius: 20,
                background: 'rgba(13,35,66,.86)',
                border: '1px solid rgba(103,215,255,.2)',
                opacity: s,
                transform: `translateY(${(1 - s) * 20}px) rotate(${p.r}deg)`,
              }}
            >
              <div style={{fontSize: 12, color: COLORS.cyan, letterSpacing: 3}}>0{i + 1}</div>
              <div style={{fontSize: 36, fontWeight: 700, marginTop: 6}}>{p.t}</div>
              <div style={{fontSize: 18, color: COLORS.muted, marginTop: 4}}>{p.s}</div>
            </div>
          );
        })}
      </div>
    </Scene>
  );
};

const Reveal: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const a1 = spring({frame: frame - 0, fps, config: {damping: 16, stiffness: 150}});
  const a2 = spring({frame: frame - 10, fps, config: {damping: 16, stiffness: 150}});
  const a3 = spring({frame: frame - 20, fps, config: {damping: 16, stiffness: 145}});
  const a4 = spring({frame: frame - 34, fps, config: {damping: 16, stiffness: 140}});

  return (
    <Scene>
      <Gradient />
      <Grid opacity={0.05} />
      <div
        style={{
          position: 'absolute',
          inset: 0,
          display: 'flex',
          flexDirection: 'column',
          alignItems: 'center',
          justifyContent: 'center',
        }}
      >
        <div
          style={{
            height: 44,
            opacity: a1,
            transform: `translateY(${(1 - a1) * 18}px)`,
            display: 'flex',
            alignItems: 'center',
          }}
        >
          <div style={{fontSize: 22, letterSpacing: 12, color: COLORS.cyan, fontWeight: 700}}>
            隆重推出
          </div>
        </div>
        <div
          style={{
            height: 72,
            opacity: a2,
            transform: `translateY(${(1 - a2) * 18}px)`,
            display: 'flex',
            alignItems: 'center',
            marginTop: 4,
          }}
        >
          <div style={{fontSize: 44, color: COLORS.muted, letterSpacing: 4}}>
            班级管理软件
          </div>
        </div>
        <div
          style={{
            height: 128,
            opacity: a3,
            transform: `translateY(${(1 - a3) * 20}px)`,
            display: 'flex',
            alignItems: 'center',
            marginTop: 2,
          }}
        >
          <div style={{fontSize: 112, fontWeight: 800, letterSpacing: -3}}>
            ClassPilot
          </div>
        </div>
        <div
          style={{
            height: 236,
            opacity: a4,
            transform: `translateY(${(1 - a4) * 26}px) scale(${0.72 + a4 * 0.28})`,
            display: 'flex',
            alignItems: 'center',
            marginTop: 14,
          }}
        >
          <Img
            src={staticFile('assets/classpilot-icon.png')}
            style={{
              width: 210,
              height: 210,
              borderRadius: 46,
              filter: 'drop-shadow(0 24px 44px rgba(0,0,0,.35))',
            }}
          />
        </div>
      </div>
    </Scene>
  );
};

type ImageSceneProps = {
  src: string;
  kicker: string;
  title: React.ReactNode;
  sub?: string;
  chips?: string[];
  fit?: 'cover' | 'contain';
  position?: string;
  phone?: boolean;
  filter?: string;
};

const ImageScene: React.FC<ImageSceneProps> = ({
  src,
  kicker,
  title,
  sub,
  chips = [],
  fit = 'cover',
  position = 'center',
  phone,
  filter,
}) => {
  const frame = useCurrentFrame();
  const zoom = interpolate(frame, [0, 60], [1.02, 1.08], clamp);
  return (
    <Scene>
      <Gradient />
      <div
        style={{
          position: 'absolute',
          inset: phone ? '70px 100px 70px 820px' : 0,
          overflow: 'hidden',
          borderRadius: phone ? 38 : 0,
          boxShadow: phone ? '0 40px 90px rgba(0,0,0,.45)' : 'none',
          border: phone ? '10px solid rgba(8,22,43,.85)' : 'none',
        }}
      >
        <Img
          src={staticFile(src)}
          style={{
            width: '100%',
            height: '100%',
            objectFit: fit,
            objectPosition: position,
            transform: phone ? 'none' : `scale(${zoom})`,
            filter,
          }}
        />
        {phone ? null : (
          <>
            <div
              style={{
                position: 'absolute',
                inset: 0,
                background:
                  'linear-gradient(90deg, rgba(7,24,47,.94) 0%, rgba(7,24,47,.62) 38%, rgba(7,24,47,.06) 70%)',
              }}
            />
            <div
              style={{
                position: 'absolute',
                inset: 0,
                background:
                  'linear-gradient(0deg, rgba(7,24,47,.82) 0%, transparent 35%)',
              }}
            />
          </>
        )}
      </div>

      <div
        style={{
          position: 'absolute',
          left: phone ? 100 : 120,
          top: phone ? '50%' : 'auto',
          bottom: phone ? 'auto' : 110,
          transform: phone ? 'translateY(-50%)' : 'none',
          width: phone ? 660 : 760,
        }}
      >
        <Heading kicker={kicker} title={title} sub={sub} frame={frame} />
        {chips.length > 0 ? (
          <div style={{display: 'flex', gap: 10, marginTop: 26, flexWrap: 'wrap', opacity: fade(frame, 12)}}>
            {chips.map((c) => (
              <span
                key={c}
                style={{
                  padding: '9px 15px',
                  borderRadius: 99,
                  background: 'rgba(255,255,255,.09)',
                  border: '1px solid rgba(255,255,255,.12)',
                  color: COLORS.text,
                  fontSize: 15,
                }}
              >
                {c}
              </span>
            ))}
          </div>
        ) : null}
      </div>

      <div
        style={{
          position: 'absolute',
          right: 44,
          bottom: 28,
          fontSize: 12,
          letterSpacing: 3,
          color: 'rgba(245,240,230,.45)',
        }}
      >
        CLASSPILOT · REAL UI
      </div>
    </Scene>
  );
};

const NoticeScene: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const s = spring({frame, fps, config: {damping: 18, stiffness: 100}});
  return (
    <Scene>
      <Gradient />
      <Grid />
      <div style={{position: 'absolute', left: 140, top: '50%', transform: 'translateY(-50%)', width: 720}}>
        <Heading
          kicker="NOTICE"
          title={<>上下课，<br />一眼就知道。</>}
          sub="轻量气泡提醒，不抢焦点、不挡 PPT。"
          frame={frame}
        />
      </div>
      <div
        style={{
          position: 'absolute',
          right: 260,
          top: 120,
          width: 540,
          height: 880,
          borderRadius: 34,
          background: '#0A1A30',
          border: '8px solid rgba(8,22,43,.9)',
          boxShadow: '0 30px 70px rgba(0,0,0,.4)',
          overflow: 'hidden',
        }}
      >
        <Img
          src={staticFile('assets/app-pet.png')}
          style={{width: '100%', height: '100%', objectFit: 'cover', opacity: 0.55}}
        />
        <div
          style={{
            position: 'absolute',
            left: 26,
            top: 44,
            right: 26,
            padding: '20px 22px',
            borderRadius: 18,
            background: '#FFFFFF',
            color: '#1F2329',
            boxShadow: '0 16px 36px rgba(0,0,0,.2)',
            opacity: s,
            transform: `translateY(${(1 - s) * 14}px)`,
          }}
        >
          <div style={{fontSize: 14, color: '#2F6BFF', fontWeight: 700}}>上课</div>
          <div style={{fontSize: 24, fontWeight: 700, marginTop: 6}}>数学 · 10:00–10:45</div>
          <div style={{display: 'flex', justifyContent: 'space-between', marginTop: 12}}>
            <span style={{fontSize: 13, color: '#8A94A6'}}>22:57</span>
            <span style={{fontSize: 13, color: '#8A94A6'}}>ClassPilot</span>
          </div>
          <div style={{height: 3, marginTop: 12, borderRadius: 3, background: '#E8F0FF'}}>
            <div style={{width: '62%', height: '100%', borderRadius: 3, background: '#2F6BFF'}} />
          </div>
        </div>
        <div
          style={{
            position: 'absolute',
            left: 26,
            bottom: 30,
            padding: '10px 14px',
            borderRadius: 99,
            background: 'rgba(255,255,255,.09)',
            color: COLORS.muted,
            fontSize: 13,
          }}
        >
          可关闭 · 可调停留秒数
        </div>
      </div>
    </Scene>
  );
};
const PickScene: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const s = spring({frame, fps, config: {damping: 20, stiffness: 120}});
  return (
    <Scene>
      <Gradient />

      <div
        style={{
          position: 'absolute',
          left: 150,
          top: 120,
          width: 750,
        }}
      >
        <Heading
          kicker="RANDOM PICKER"
          title={<>随机抽签，<br />抽过不重复。</>}
          sub="真随机、按小组抽、抽过的人自动避开。"
          frame={frame}
        />
      </div>
      <div
        style={{
          position: 'absolute',
          right: 260,
          top: 210,
          width: 540,
          padding: '34px 36px',
          borderRadius: 26,
          background: '#F8FAFF',
          border: '3px solid #2F6BFF',
          boxShadow: '0 30px 70px rgba(0,0,0,.3)',
          color: '#2463D4',
          opacity: s,
          transform: `scale(${0.92 + s * 0.08})`,
        }}
      >
        <div style={{fontSize: 17, color: '#8A94A6'}}>抽中的是</div>
        <div style={{fontSize: 24, fontWeight: 700, letterSpacing: 2, marginTop: 10}}>
          20260125
        </div>
        <div style={{fontSize: 64, fontWeight: 800, marginTop: 14}}>×××</div>
        <div style={{fontSize: 12, color: '#8A94A6', marginTop: 8}}>演示数据 · 姓名已打码</div>
      </div>
    </Scene>
  );
};

const DutyScene: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const s = spring({frame, fps, config: {damping: 18, stiffness: 80}});
  const rows = [
    ['擦黑板', '王同学'],
    ['讲台整理', '李同学'],
    ['走廊卫生', '张同学'],
  ];
  return (
    <Scene>
      <Gradient />
      <Grid />
      <div style={{position: 'absolute', left: 140, top: 150, width: 760}}>
        <Heading
          kicker="DUTY / WEEK"
          title={<>今天谁值日，<br />屏幕自己说。</>}
          sub="值日 / 值周直接显示；不再每天问“今天谁扫地”。"
          frame={frame}
        />
      </div>
      <div
        style={{
          position: 'absolute',
          right: 250,
          top: 200,
          width: 560,
          padding: 32,
          borderRadius: 28,
          background: 'rgba(13,35,66,.9)',
          border: '1px solid rgba(103,215,255,.22)',
          opacity: s,
          transform: `translateY(${(1 - s) * 20}px)`,
        }}
      >
        <div style={{fontSize: 13, color: COLORS.cyan, letterSpacing: 3}}>第 9 周 · 单周</div>
        <div style={{fontSize: 34, fontWeight: 800, marginTop: 8}}>今日值日 · 第三组</div>
        <div style={{marginTop: 20, display: 'grid', gap: 12}}>
          {rows.map(([task, name]) => (
            <div
              key={task}
              style={{
                display: 'flex',
                justifyContent: 'space-between',
                padding: '12px 16px',
                borderRadius: 14,
                background: 'rgba(255,255,255,.06)',
                fontSize: 19,
              }}
            >
              <span style={{color: COLORS.muted}}>{task}</span>
              <span style={{fontWeight: 600}}>{name}</span>
            </div>
          ))}
        </div>
        <div style={{fontSize: 12, color: COLORS.dim, marginTop: 16}}>演示数据 · 姓名已打码</div>
      </div>
    </Scene>
  );
};
const PairScene: React.FC = () => {
  const frame = useCurrentFrame();
  return (
    <Scene>
      <Gradient />
      <Grid />
      <div
        style={{
          position: 'absolute',
          left: 100,
          top: '50%',
          transform: 'translateY(-50%)',
          width: 720,
        }}
      >
        <Kicker>PHONE PAIR</Kicker>
        <div
          style={{
            fontSize: 62,
            fontWeight: 800,
            lineHeight: 1.2,
            letterSpacing: -1,
            marginTop: 16,
            opacity: fade(frame),
            transform: `translateY(${rise(frame)}px)`,
          }}
        >
          扫码输码
          <br />
          码上解锁
          <br />
          <span style={{color: COLORS.cyan}}>远程控制功能</span>
        </div>
        <div
          style={{
            marginTop: 26,
            maxWidth: 680,
            fontSize: 17,
            lineHeight: 1.7,
            color: COLORS.muted,
            opacity: fade(frame, 12),
          }}
        >
          资源有限，非同一局域网连接功能仅限非寒暑假周一至周五每天7点至22点
        </div>
      </div>
      <div
        style={{
          position: 'absolute',
          right: 220,
          top: 70,
          width: 560,
          height: 940,
          borderRadius: 42,
          background: '#FFFFFF',
          border: '10px solid #0B1B33',
          boxShadow: '0 40px 90px rgba(0,0,0,.42)',
          overflow: 'hidden',
        }}
      >
        <Img
          src={staticFile('assets/phone-pair.png')}
          style={{width: '100%', height: '100%', objectFit: 'contain'}}
        />
      </div>
    </Scene>
  );
};

const PhoneZoomScene: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const features = [
    ['当前课程', '现在上什么、几点下课，一眼看到'],
    ['抽签', '真随机，抽过不重复'],
    ['计时', '倒计时 / 正计时，超时提醒'],
    ['课表展示', '今日课表与改课入口'],
  ];
  const zoom = 1 + (frame / 240) * 0.18;

  return (
    <Scene>
      <Gradient />
      <Grid />
      <div style={{position: 'absolute', left: 100, top: 120, width: 760}}>
        <Kicker>PHONE REMOTE</Kicker>
        <div
          style={{
            fontSize: 56,
            fontWeight: 800,
            lineHeight: 1.18,
            letterSpacing: -1,
            marginTop: 14,
            opacity: fade(frame),
          }}
        >
          老师不用装 App，
          <br />
          <span style={{color: COLORS.cyan}}>手机就能管教室。</span>
        </div>
        <div style={{marginTop: 26, display: 'grid', gap: 14}}>
          {features.map(([title, text], i) => {
            const s = spring({frame: frame - 20 - i * 12, fps, config: {damping: 18, stiffness: 120}});
            return (
              <div
                key={title}
                style={{
                  display: 'flex',
                  alignItems: 'center',
                  gap: 16,
                  opacity: s,
                  transform: `translateX(${(1 - s) * 18}px)`,
                }}
              >
                <span style={{width: 9, height: 9, borderRadius: 99, background: COLORS.cyan}} />
                <span style={{fontSize: 23, fontWeight: 700, width: 130}}>{title}</span>
                <span style={{fontSize: 17, color: COLORS.muted}}>{text}</span>
              </div>
            );
          })}
        </div>
      </div>
      <div
        style={{
          position: 'absolute',
          right: 180,
          top: 40,
          width: 600,
          height: 1000,
          borderRadius: 46,
          border: '10px solid #0B1B33',
          background: '#FFFFFF',
          boxShadow: '0 40px 90px rgba(0,0,0,.42)',
          overflow: 'hidden',
        }}
      >
        <Img
          src={staticFile('assets/phone-main.png')}
          style={{
            width: '100%',
            height: '100%',
            objectFit: 'contain',
            transform: `scale(${zoom})`,
            transformOrigin: '50% 42%',
          }}
        />
      </div>
    </Scene>
  );
};

const PermissionScene: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const tap = spring({frame: frame - 42, fps, config: {damping: 18, stiffness: 160}});
  const shake = frame > 52 ? Math.sin((frame - 52) * 1.05) * Math.max(0, 1 - (frame - 52) / 60) * 12 : 0;
  const toast = fade(frame, 58, 12);

  return (
    <Scene>
      <Gradient />
      <Grid />
      <div style={{position: 'absolute', left: 120, top: 160, width: 740}}>
        <Kicker>PERMISSION</Kicker>
        <div
          style={{
            fontSize: 66,
            fontWeight: 800,
            lineHeight: 1.18,
            letterSpacing: -1,
            marginTop: 14,
            opacity: fade(frame),
          }}
        >
          权限分明，
          <br />
          不是谁都能改。
        </div>
        <div style={{fontSize: 21, color: COLORS.muted, lineHeight: 1.6, marginTop: 22, opacity: fade(frame, 10)}}>
          普通同学只能查看；改课、传旨、
          <br />
          管理授权需要班主任/授权码。
        </div>
      </div>

      <div
        style={{
          position: 'absolute',
          right: 260,
          top: 120,
          width: 520,
          padding: 26,
          borderRadius: 30,
          background: '#F7F9FD',
          border: '10px solid #0B1B33',
          boxShadow: '0 40px 90px rgba(0,0,0,.4)',
          transform: `translateX(${shake}px)`,
        }}
      >
        <div style={{fontSize: 14, color: '#2F6BFF', fontWeight: 700}}>ClassPilot · 永久授权</div>
        <div style={{fontSize: 28, fontWeight: 800, color: '#1F2329', marginTop: 10}}>数学老师 · 班主任</div>
        <div style={{fontSize: 15, color: '#8A94A6', marginTop: 6}}>永久有效 · 设备：教室电脑</div>
        <div
          style={{
            marginTop: 28,
            padding: '16px 18px',
            borderRadius: 14,
            background: '#FFF1F1',
            color: '#D92D20',
            fontSize: 18,
            fontWeight: 700,
            textAlign: 'center',
          }}
        >
          删除我的永久授权码
        </div>
        <div
          style={{
            marginTop: 18,
            padding: '12px 16px',
            borderRadius: 12,
            background: '#F3F5F9',
            color: '#5C6472',
            fontSize: 14,
            lineHeight: 1.5,
          }}
        >
          同学：为什么我点不动？
          <br />
          因为删除权限只属于本人、班主任或开发者。
        </div>
        <div
          style={{
            position: 'absolute',
            right: 82,
            top: 176 + (1 - tap) * 160,
            width: 46,
            height: 46,
            borderRadius: 99,
            background: 'rgba(47,107,255,.85)',
            border: '3px solid #FFFFFF',
            boxShadow: '0 10px 24px rgba(0,0,0,.25)',
            opacity: tap,
          }}
        />
        <div
          style={{
            marginTop: 18,
            padding: '12px 16px',
            borderRadius: 12,
            background: '#D92D20',
            color: '#FFFFFF',
            fontSize: 15,
            fontWeight: 700,
            textAlign: 'center',
            opacity: toast,
          }}
        >
          没有权限 · 只有本人/班主任/开发者可以删除
        </div>
      </div>
    </Scene>
  );
};


const Temporary: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const s = spring({frame: frame - 4, fps, config: {damping: 18, stiffness: 80}});
  return (
    <Scene>
      <Gradient />
      <div style={{position: 'absolute', inset: 0, opacity: 0.16, filter: 'blur(6px)'}}>
        <Img
          src={staticFile('assets/timetable.png')}
          style={{width: '100%', height: '100%', objectFit: 'cover'}}
        />
      </div>
      <div style={{position: 'absolute', left: 140, top: 130, width: 780}}>
        <Heading
          kicker="TODAY ONLY"
          title="临时调课，只改今天。"
          sub="改自习、提前放学、取消一节；第二天自动恢复原课表。"
          frame={frame}
        />
      </div>
      <div
        style={{
          position: 'absolute',
          right: 230,
          top: 220,
          width: 620,
          padding: 34,
          borderRadius: 28,
          background: '#FFFFFF',
          color: '#1F2329',
          boxShadow: '0 30px 80px rgba(0,0,0,.3)',
          opacity: s,
          transform: `translateY(${(1 - s) * 24}px)`,
        }}
      >
        <div style={{fontSize: 12, color: '#8A94A6'}}>今天 · 第 3 节</div>
        <div style={{display: 'flex', alignItems: 'center', gap: 18, marginTop: 12}}>
          <div style={{fontSize: 40, fontWeight: 700, color: '#8A94A6', textDecoration: 'line-through'}}>
            物理
          </div>
          <div style={{fontSize: 34, color: '#2F6BFF'}}>→</div>
          <div style={{fontSize: 44, fontWeight: 800, color: '#2463D4'}}>自习</div>
        </div>
        <div style={{fontSize: 15, color: '#5C6472', marginTop: 16}}>
          10:25–11:10 · 仅当天生效
        </div>
        <div
          style={{
            marginTop: 20,
            padding: '10px 14px',
            borderRadius: 12,
            background: '#E8F0FF',
            color: '#2463D4',
            fontSize: 14,
            fontWeight: 600,
          }}
        >
          保存后，桌面课表立即同步
        </div>
      </div>
    </Scene>
  );
};

const RoomScene: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  return (
    <Scene>
      <Gradient />
      <Grid />
      <div
        style={{
          position: 'absolute',
          inset: 0,
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'center',
          gap: 80,
        }}
      >
        <div style={{width: 680}}>
          <Heading
            kicker="MULTI-ROOM RELAY"
            title={<>一个服务器，<br />多个班互不串。</>}
            sub="每个班一个房间码，手机只连自己的电脑。旧版单教室兼容。"
            frame={frame}
          />
        </div>
        <div
          style={{
            width: 720,
            padding: 38,
            borderRadius: 30,
            background: 'rgba(13,35,66,.9)',
            border: '1px solid rgba(103,215,255,.25)',
            opacity: fade(frame, 5),
            transform: `translateY(${rise(frame, 5, 18)}px)`,
          }}
        >
          <div style={{fontSize: 13, color: COLORS.dim, letterSpacing: 3}}>CLASSROOM ROOM</div>
          <div style={{fontSize: 58, fontWeight: 800, letterSpacing: 5, marginTop: 12}}>5MSRX6VC</div>
          <div style={{fontSize: 17, color: COLORS.muted, marginTop: 12}}>
            https://gy7.tail98ac9d.ts.net/banji/5MSRX6VC/
          </div>
          <div style={{display: 'flex', gap: 12, marginTop: 28}}>
            {['独立房间', '独立密钥', '最多 200 间'].map((x, i) => {
              const s = spring({frame: frame - 10 - i * 8, fps, config: {damping: 17, stiffness: 130}});
              return (
                <span
                  key={x}
                  style={{
                    padding: '9px 14px',
                    borderRadius: 99,
                    background: 'rgba(103,215,255,.12)',
                    color: COLORS.cyan,
                    fontSize: 14,
                    opacity: s,
                    transform: `scale(${1 + (1 - s) * 1.4})`,
                    transformOrigin: 'center',
                  }}
                >
                  {x}
                </span>
              );
            })}
          </div>
        </div>
      </div>
    </Scene>
  );
};

const UpdateScene: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const card = spring({frame: frame - 8, fps, config: {damping: 18, stiffness: 110}});
  const b1 = spring({frame: frame - 18, fps, config: {damping: 17, stiffness: 130}});
  const b2 = spring({frame: frame - 26, fps, config: {damping: 17, stiffness: 130}});
  const b3 = spring({frame: frame - 34, fps, config: {damping: 17, stiffness: 130}});
  return (
    <Scene>
      <Gradient />
      <Grid />
      <div
        style={{
          position: 'absolute',
          inset: 0,
          display: 'flex',
          flexDirection: 'column',
          alignItems: 'center',
          justifyContent: 'center',
          textAlign: 'center',
        }}
      >
        <Heading
          kicker="AUTO UPDATE"
          title="有新版本，但不强制。"
          sub="每次启动检查 GitHub 正式版；立即更新 / 明天提醒 / 跳过此版本。"
          frame={frame}
          align="center"
        />
        <div
          style={{
            marginTop: 46,
            width: 1080,
            padding: 30,
            borderRadius: 24,
            background: 'rgba(13,35,66,.88)',
            border: '1px solid rgba(103,215,255,.2)',
            display: 'flex',
            alignItems: 'center',
            justifyContent: 'space-between',
            opacity: card,
            transform: `translateY(${(1 - card) * 18}px)`,
          }}
        >
          <div style={{textAlign: 'left'}}>
            <div style={{fontSize: 13, color: COLORS.dim}}>发现新版本</div>
            <div style={{fontSize: 44, fontWeight: 800, marginTop: 6}}>v1.10.0</div>
            <div style={{fontSize: 14, color: COLORS.muted, marginTop: 4}}>当前 v1.9.6</div>
          </div>
          <div style={{display: 'flex', gap: 10}}>
            <span style={{padding: '12px 20px', borderRadius: 12, background: COLORS.blue, fontWeight: 700, opacity: b1, transform: `translateY(${(1 - b1) * 12}px)`}}>
              立即更新
            </span>
            <span style={{padding: '12px 20px', borderRadius: 12, background: 'rgba(255,255,255,.08)', opacity: b2, transform: `translateY(${(1 - b2) * 12}px)`}}>
              明天提醒
            </span>
            <span style={{padding: '12px 20px', borderRadius: 12, background: 'rgba(255,255,255,.08)', opacity: b3, transform: `translateY(${(1 - b3) * 12}px)`}}>
              跳过
            </span>
          </div>
        </div>
      </div>
    </Scene>
  );
};

const PrivacyScene: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const items = [
    ['本地存储', '花名册与设置\n只存在本机'],
    ['不上传', '不采集学生信息\n不做行为分析'],
    ['无广告', '没有弹窗广告\n没有付费墙'],
  ];
  return (
    <Scene>
      <Gradient />
      <Grid />
      <div
        style={{
          position: 'absolute',
          inset: 0,
          display: 'flex',
          flexDirection: 'column',
          alignItems: 'center',
          justifyContent: 'center',
          textAlign: 'center',
        }}
      >
        <Heading
          kicker="PRIVACY"
          title="它是一个工具，不是监控软件。"
          frame={frame}
          align="center"
        />
        <div style={{display: 'flex', gap: 24, marginTop: 54, width: 1640}}>
          {items.map(([title, text], i) => {
            const s = spring({frame: frame - 8 - i * 4, fps, config: {damping: 18, stiffness: 80}});
            return (
              <div
                key={title}
                style={{
                  flex: 1,
                  padding: '38px 36px 34px',
                  borderRadius: 24,
                  background: 'rgba(13,35,66,.82)',
                  border: '1px solid rgba(103,215,255,.22)',
                  opacity: s,
                  transform: `translateY(${(1 - s) * 18}px)`,
                }}
              >
                <div style={{fontSize: 16, color: COLORS.cyan, letterSpacing: 3}}>0{i + 1}</div>
                <div style={{fontSize: 38, fontWeight: 700, marginTop: 10}}>{title}</div>
                <div style={{fontSize: 21, color: COLORS.muted, lineHeight: 1.65, marginTop: 12, whiteSpace: 'pre-line'}}>
                  {text}
                </div>
              </div>
            );
          })}
        </div>
      </div>
    </Scene>
  );
};

const OpenSource: React.FC = () => {
  const frame = useCurrentFrame();
  return (
    <Scene>
      <Gradient />
      <Grid />
      <div
        style={{
          position: 'absolute',
          inset: 0,
          display: 'flex',
          flexDirection: 'column',
          alignItems: 'center',
          justifyContent: 'center',
          textAlign: 'center',
        }}
      >
        <Kicker>OPEN SOURCE</Kicker>
        <div style={{fontSize: 78, fontWeight: 800, marginTop: 14, letterSpacing: -1}}>
          文档、代码、更新，全部开放。
        </div>
        <div style={{fontSize: 24, color: COLORS.muted, marginTop: 20}}>
          免费使用 · 不设付费墙 · 捐赠自愿
        </div>
        <div
          style={{
            marginTop: 44,
            display: 'flex',
            gap: 18,
            fontSize: 18,
            color: COLORS.text,
            opacity: fade(frame, 10),
          }}
        >
          <span style={{padding: '12px 20px', borderRadius: 99, background: 'rgba(255,255,255,.08)'}}>
            github.com/winter-QB/ClassPilot
          </span>
          <span style={{padding: '12px 20px', borderRadius: 99, background: 'rgba(47,107,255,.85)'}}>
            公众号回复 ClassPilot
          </span>
        </div>
      </div>
    </Scene>
  );
};

const Outro: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const a1 = spring({frame: frame - 6, fps, config: {damping: 16, stiffness: 140}});
  const a2 = spring({frame: frame - 20, fps, config: {damping: 16, stiffness: 135}});
  const a3 = spring({frame: frame - 34, fps, config: {damping: 16, stiffness: 130}});
  const a4 = spring({frame: frame - 48, fps, config: {damping: 16, stiffness: 125}});
  const a5 = spring({frame: frame - 62, fps, config: {damping: 16, stiffness: 120}});
  const fadeOut = interpolate(frame, [280, 300], [0, 1], clamp);

  return (
    <Scene>
      <Gradient />
      <Grid />
      <div
        style={{
          position: 'absolute',
          inset: 0,
          display: 'flex',
          flexDirection: 'column',
          alignItems: 'center',
          justifyContent: 'center',
        }}
      >
        <div
          style={{
            opacity: a1,
            transform: `translateY(${(1 - a1) * 22}px)`,
            display: 'flex',
            alignItems: 'center',
            justifyContent: 'center',
            height: 206,
          }}
        >
          <Img src={staticFile('assets/classpilot-icon.png')} style={{width: 190, height: 190, borderRadius: 44}} />
        </div>
        <div
          style={{
            opacity: a2,
            transform: `translateY(${(1 - a2) * 20}px)`,
            height: 112,
            display: 'flex',
            alignItems: 'center',
          }}
        >
          <div style={{fontSize: 92, fontWeight: 800, letterSpacing: -2}}>ClassPilot</div>
        </div>
        <div
          style={{
            opacity: a3,
            transform: `translateY(${(1 - a3) * 18}px)`,
            height: 46,
            display: 'flex',
            alignItems: 'center',
          }}
        >
          <div style={{fontSize: 28, color: COLORS.muted}}>让班级事务井井有条。</div>
        </div>
        <div
          style={{
            opacity: a4,
            transform: `translateY(${(1 - a4) * 16}px)`,
            height: 42,
            display: 'flex',
            alignItems: 'center',
            marginTop: 10,
          }}
        >
          <div style={{fontSize: 17, color: COLORS.dim, letterSpacing: 2}}>
            WINDOWS 10 / 11 · 免费开源
          </div>
        </div>
        <div
          style={{
            opacity: a5,
            transform: `translateY(${(1 - a5) * 14}px)`,
            display: 'flex',
            gap: 14,
            marginTop: 16,
            fontSize: 16,
          }}
        >
          <span style={{padding: '10px 18px', borderRadius: 99, background: 'rgba(255,255,255,.08)'}}>
            GitHub · winter-QB/ClassPilot
          </span>
          <span style={{padding: '10px 18px', borderRadius: 99, background: 'rgba(47,107,255,.85)'}}>
            公众号回复 ClassPilot
          </span>
        </div>
      </div>
      <AbsoluteFill style={{backgroundColor: '#000000', opacity: fadeOut}} />
    </Scene>
  );
};

const BackgroundMusic: React.FC = () => {
  const {durationInFrames} = useVideoConfig();
  return (
    <Audio
      src={staticFile('music/bgm.m4a')}
      trimBefore={39}
      durationInFrames={durationInFrames}
      volume={(f) =>
        interpolate(
          f,
          [0, 30, durationInFrames - 60, durationInFrames - 1],
          [0, 1, 1, 0],
          clamp,
        )
      }
    />
  );
};

const PromoBody: React.FC = () => {
  const frame = useCurrentFrame();
  const scenes = [
    <Hook />,
    <Question />,
    <Pain />,
    <ProblemBeat
      kind="timetable"
      no="01"
      title={<>课表改了，<br />怎么让全班都知道？</>}
      note="黑板、群消息、口头通知，总有人没看到。"
    />,
    <ProblemBeat
      kind="pick"
      no="02"
      title={<>抽签，<br />还在凭感觉点学号？</>}
      note="点过的人又抽到，重抽一次才公平。"
      flip
    />,
    <ProblemBeat
      kind="timer"
      no="03"
      title={<>倒计时，<br />老师总得盯着手机？</>}
      note="手机在讲台上响，全班都听见了。"
    />,
    <ProblemBeat
      kind="message"
      no="04"
      title={<>老师不在教室，<br />话怎么带到？</>}
      note="跑一趟办公室，回来上课铃已经响了。"
      flip
    />,
    <Bridge />,
    <Reveal />,
    <ImageScene
      key="timetable"
      src="assets/timetable.png"
      kicker="TIMETABLE"
      title={<>课表，<br />常驻屏幕边上。</>}
      sub="上课、下课、放学自动提醒；不弹全屏，不挡 PPT。"
      chips={['今日课表', '上下课提醒', '铃声校准']}
    />,
    <NoticeScene key="notice" />,
    <PickScene key="pick" />,
    <ImageScene
      key="timer"
      src="assets/app-timer-timeout.png"
      kicker="TIMER"
      title={<>倒计时，<br />电脑自己会喊。</>}
      sub="倒计时 / 正计时；超时全屏提醒，不需要老师一直看手机。"
      chips={['倒计时', '正计时', '超时提醒']}
    />,
    <DutyScene key="duty" />,
    <Temporary key="temp" />,
    <PairScene key="pair" />,
    <PhoneZoomScene key="phone" />,
    <ImageScene
      key="decree"
      src="assets/phone-decree.png"
      kicker="DECREE"
      title={<>一句话，<br />送到教室屏幕。</>}
      sub="气泡或全屏霸屏；必须署名 + 收件人。"
      chips={['传旨', '署名', '收件人']}
      phone
      fit="contain"
    />,
    <PermissionScene key="perm" />,
    <RoomScene key="room" />,
    <UpdateScene key="update" />,
    <PrivacyScene key="privacy" />,
    <OpenSource key="open" />,
    <Outro key="outro" />,
  ];
  const durations = [120, 120, 120, 120, 120, 120, 120, 120, 240, 120, 120, 120, 120, 120, 120, 120, 240, 120, 240, 120, 120, 120, 240, 300];

  return (
    <AbsoluteFill style={{backgroundColor: COLORS.bg}}>
      <BackgroundMusic />
      {(() => {
        let from = 0;
        return scenes.map((scene, i) => {
          const duration = durations[i] ?? 120;
          const sequence = (
            <Sequence key={i} from={from} durationInFrames={duration}>
              {scene}
            </Sequence>
          );
          from += duration;
          return sequence;
        });
      })()}
      <AbsoluteFill
        style={{
          backgroundColor: '#000000',
          opacity: interpolate(frame, [0, 20], [1, 0], clamp),
          pointerEvents: 'none',
        }}
      />
    </AbsoluteFill>
  );
};

export const ClassPilotPromo: React.FC = () => {
  const {width} = useVideoConfig();
  const scale = width / 1920;
  return (
    <AbsoluteFill style={{backgroundColor: COLORS.bg}}>
      <div
        style={{
          position: 'absolute',
          width: 1920,
          height: 1080,
          transform: `scale(${scale})`,
          transformOrigin: 'top left',
        }}
      >
        <PromoBody />
      </div>
    </AbsoluteFill>
  );
};
