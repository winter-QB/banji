import React from 'react';
import {Composition} from 'remotion';
import {ClassPilotPromo} from './ClassPilotPromo18';

export const RemotionRoot: React.FC = () => {
  return (
    <>
      <Composition
        id="ClassPilotPromo"
        component={ClassPilotPromo}
        durationInFrames={1080}
        fps={30}
        width={3840}
        height={2160}
      />
      <Composition
        id="ClassPilotPromoPreview"
        component={ClassPilotPromo}
        durationInFrames={1080}
        fps={30}
        width={1920}
        height={1080}
      />
    </>
  );
};
