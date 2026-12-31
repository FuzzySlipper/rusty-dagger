// The figure viewer the pictures are taken in: a skinned GLB under the light of an open street.
import * as T from "three";
import { GLTFLoader } from "three/examples/jsm/loaders/GLTFLoader.js";

let gl, figure, mixer;
const scene = new T.Scene();
window.load = async url => {
  gl = new T.WebGLRenderer({ antialias: true, preserveDrawingBuffer: true });
  gl.setPixelRatio(1);
  gl.autoClear = false;
  gl.setScissorTest(true);
  gl.shadowMap.enabled = true;
  gl.shadowMap.type = T.PCFSoftShadowMap;
  const file = await new GLTFLoader().loadAsync(url);
  figure = file.scene;
  figure.traverse(m => {
    if (m.isMesh) Object.assign(m, { frustumCulled: false, castShadow: true, receiveShadow: true });
  });
  mixer = new T.AnimationMixer(figure);
  mixer.clips = Object.fromEntries(file.animations.map(c => [c.name, c]));
  const key = new T.DirectionalLight(0xfff6e8, 1.7),
    rim = new T.DirectionalLight(0xd8e4ff, 0.7);
  key.position.set(2.2, 3.2, 2.8);
  rim.position.set(-2.4, 2, -2.5);
  key.castShadow = true;
  key.shadow.mapSize.set(4096, 4096);
  key.shadow.camera = new T.OrthographicCamera(-1.3, 1.3, 1.3, -1.3, 0.1, 12);
  key.shadow.normalBias = 0.012;
  key.shadow.bias = -0.0003;
  key.shadow.radius = 3;
  key.target.position.set(0, 0.95, 0);
  scene.background = new T.Color(0x30343b);
  scene.add(
    figure,
    key,
    key.target,
    rim,
    new T.HemisphereLight(0xffffff, 0x4b515e, 1.4),
    new T.AmbientLight(0xffffff, 0.35),
  );
};
// views side by side: {clip, time, yaw, height: metres shown, at: metres up | bone}
window.shoot = (views, w, h) => {
  gl.setSize(w * views.length, h, false);
  views.forEach((v, i) => {
    mixer.stopAllAction();
    mixer.clipAction(mixer.clips[v.clip]).play();
    mixer.setTime(v.time);
    figure.updateMatrixWorld(true);
    const at = new T.Vector3(0, v.at ?? 0.97, 0);
    if (v.bone)
      figure
        .getObjectByName(v.bone)
        .getWorldPosition(at)
        .add(new T.Vector3(0, v.lift ?? 0, 0));
    const far = v.height / 2 / Math.tan((12 * Math.PI) / 180),
      yaw = (v.yaw * Math.PI) / 180,
      eye = new T.PerspectiveCamera(24, w / h, 0.05, 50);
    eye.position.set(at.x + far * Math.sin(yaw), at.y, at.z + far * Math.cos(yaw));
    eye.lookAt(at);
    gl.setViewport(i * w, 0, w, h);
    gl.setScissor(i * w, 0, w, h);
    gl.clear();
    gl.render(scene, eye);
  });
  return gl.domElement.toDataURL("image/png");
};
window.ready = true;
