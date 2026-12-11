import React from 'react';
import {Composition} from 'remotion';
import {ClassPilotPromo} from './ClassPilotPromo18';

export const RemotionRoot: React.FC = () => {
  return (
    <><Composition
        id="ClassPilotPromo"
        component={ClassPilotPromo}
        durationInFrames={3540}
        fps={55.7442}
        width={3840}
        height={2160}
      />

    </>
  );
};
