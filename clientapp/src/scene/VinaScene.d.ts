import React from 'react';
export const VinaScene: React.FC<{ load: () => Promise<any>; data?: any; items?: { label: string; note: string }[]; onPick?: (i: number) => void; label: string; className?: string }>;
