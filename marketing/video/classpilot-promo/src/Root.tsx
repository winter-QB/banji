import React from 'react';
import {Composition} from 'remotion';
import {ClassPilotPromo} from './ClassPilotPromo18';

export const RemotionRoot: React.FC = () => {
  return (
    <><Composition
        id="ClassPilotPromo"
        component={ClassPilotPromo}
        durationInFrames={3000}
        fps={59.94}
        width={3840}
        height={2160}
      />

    </>
  );
};
